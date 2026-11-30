using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace InternetTrafficMonitor.Core;

public sealed record OutboundBlockRule(string ExecutablePath, bool Enabled);
public sealed record FirewallSnapshot(IReadOnlyList<OutboundBlockRule> Rules, FirewallWriteResult BlockAvailability);

public enum FirewallWriteResult
{
    Success,
    InvalidTarget,
    AccessDenied,
    PolicyManaged,
    ProfileDisabled,
    Failed
}

public static class FirewallRules
{
    private const string RuleGroup = "Internet Traffic Monitor per-application rules";
    private const string RulePrefix = "CloudCoreSoft.InternetTrafficMonitor.Outbound.";
    private const string LegacyRuleGroup = "NetScope per-application rules";
    private const string LegacyRulePrefix = "NetScope.Outbound.";
    private const int Outbound = 2;
    private const int Block = 0;
    private const int AnyProtocol = 256;
    private const int AllProfiles = int.MaxValue;
    private const int AccessDenied = unchecked((int)0x80070005);
    private const int NotFound = unchecked((int)0x80070002);

    public static FirewallSnapshot Read()
    {
        dynamic policy = CreateComObject("HNetCfg.FwPolicy2");
        dynamic? rules = null;
        try
        {
            rules = policy.Rules;
            var result = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (dynamic rule in rules)
            {
                try
                {
                    if ((string?)rule.Grouping is not (RuleGroup or LegacyRuleGroup))
                        continue;

                    string? path = NormalizePath((string?)rule.ApplicationName);
                    if (path is not null && (Matches((object)rule, path, RuleGroup, RulePrefix) ||
                                             Matches((object)rule, path, LegacyRuleGroup, LegacyRulePrefix)))
                        result[path] = result.GetValueOrDefault(path) || (bool)rule.Enabled;
                }
                finally
                {
                    Release(rule);
                }
            }

            return new(result.Select(rule => new OutboundBlockRule(rule.Key, rule.Value)).ToArray(),
                CheckBlockAvailability(policy));
        }
        finally
        {
            Release(rules);
            Release(policy);
        }
    }

    public static FirewallWriteResult SetBlock(string path, bool blocked)
    {
        string? target = NormalizePath(path);
        if (target is null || (blocked && (!File.Exists(target) ||
            string.Equals(target, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase))))
            return FirewallWriteResult.InvalidTarget;

        dynamic? policy = null;
        dynamic? rules = null;
        dynamic? existing = null;
        dynamic? legacy = null;
        dynamic? created = null;
        dynamic? saved = null;
        try
        {
            policy = CreateComObject("HNetCfg.FwPolicy2");
            rules = policy.Rules;
            string name = RuleName(target, RulePrefix);
            string legacyName = RuleName(target, LegacyRulePrefix);
            existing = Find((object)rules, name);
            legacy = Find((object)rules, legacyName);
            if ((existing is not null && !Matches((object)existing, target, RuleGroup, RulePrefix)) ||
                (legacy is not null && !Matches((object)legacy, target, LegacyRuleGroup, LegacyRulePrefix)))
                return FirewallWriteResult.Failed;

            if (blocked)
            {
                FirewallWriteResult availability = CheckBlockAvailability(policy);
                if (availability != FirewallWriteResult.Success)
                    return availability;

                if (existing is not null)
                {
                    existing.Enabled = true;
                }
                else
                {
                    created = CreateComObject("HNetCfg.FWRule");
                    created.Name = name;
                    created.Description = $"Managed by {MonitorProduct.Name}. Blocks outbound traffic for this executable.";
                    created.Grouping = RuleGroup;
                    created.ApplicationName = target;
                    created.Direction = Outbound;
                    created.Action = Block;
                    created.Protocol = AnyProtocol;
                    created.Profiles = AllProfiles;
                    created.Enabled = true;
                    rules.Add(created);
                }
            }
            else if (existing is not null)
            {
                rules.Remove(name);
            }

            saved = Find((object)rules, name);
            bool verified = blocked
                ? saved is not null && Matches((object)saved, target, RuleGroup, RulePrefix) && (bool)saved.Enabled
                : saved is null;
            if (!verified)
                return FirewallWriteResult.Failed;

            if (legacy is not null)
            {
                rules.Remove(legacyName);
                var remaining = Find((object)rules, legacyName);
                Release(remaining);
                if (remaining is not null)
                    return FirewallWriteResult.Failed;
            }
            return FirewallWriteResult.Success;
        }
        catch (Exception exception) when (exception.HResult == AccessDenied)
        {
            return FirewallWriteResult.AccessDenied;
        }
        catch (Exception exception) when (exception is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            return FirewallWriteResult.Failed;
        }
        finally
        {
            Release(saved);
            Release(created);
            Release(legacy);
            Release(existing);
            Release(rules);
            Release(policy);
        }
    }

    private static FirewallWriteResult CheckBlockAvailability(dynamic policy)
    {
        if ((int)policy.LocalPolicyModifyState == 1)
            return FirewallWriteResult.PolicyManaged;

        int activeProfiles = (int)policy.CurrentProfileTypes;
        foreach (int profile in new[] { 1, 2, 4 })
        {
            if ((activeProfiles & profile) != 0 && !(bool)policy.FirewallEnabled[profile])
                return FirewallWriteResult.ProfileDisabled;
        }

        return FirewallWriteResult.Success;
    }

    private static string? NormalizePath(string? path)
    {
        try
        {
            return path is not null && Path.IsPathFullyQualified(path) &&
                   string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFullPath(path)
                : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }

    private static string RuleName(string path, string prefix) =>
        prefix + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path.ToUpperInvariant())));

    private static bool Matches(object ruleObject, string path, string group, string prefix)
    {
        dynamic rule = ruleObject;
        return (string?)rule.Grouping == group && (string?)rule.Name == RuleName(path, prefix) &&
            string.Equals(NormalizePath((string?)rule.ApplicationName), path, StringComparison.OrdinalIgnoreCase) &&
            (int)rule.Action == Block && (int)rule.Direction == Outbound && (int)rule.Protocol == AnyProtocol &&
            (int)rule.Profiles == AllProfiles;
    }

    private static object? Find(object rulesObject, string name)
    {
        dynamic rules = rulesObject;
        try
        {
            return rules.Item(name);
        }
        catch (Exception exception) when (exception.HResult == NotFound)
        {
            return null;
        }
    }

    private static object CreateComObject(string progId) =>
        Activator.CreateInstance(Type.GetTypeFromProgID(progId, throwOnError: true)!)!;

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value))
            Marshal.ReleaseComObject(value);
    }
}
