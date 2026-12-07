using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CloudCoreSipClient;

internal enum CallHistoryKind
{
    Incoming,
    Outgoing,
    Missed
}

internal sealed record CallHistoryEntry(Guid Id, string Peer, string? Destination, CallHistoryKind Kind, DateTimeOffset StartedAt);

internal sealed record SipContact(Guid Id, string Name, string Destination);

internal sealed class PhoneDataStore
{
    private readonly string directory;
    private readonly string historyPath;
    private readonly string contactsPath;
    private readonly string lockName;

    internal PhoneDataStore(string? directory = null)
    {
        this.directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CloudCoreSoft", "CloudCore SIP Client")));
        historyPath = Path.Combine(this.directory, "call-history.json");
        contactsPath = Path.Combine(this.directory, "contacts.json");
        var directoryHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(this.directory.ToUpperInvariant())));
        lockName = $@"Global\CloudCoreSipClient.PhoneData.{directoryHash}";
    }

    internal CallHistoryEntry[] LoadHistory() => WithLock(() => OrderHistory(ReadHistory()));

    internal SipContact[] LoadContacts() => WithLock(() => OrderContacts(ReadContacts()));

    internal CallHistoryEntry[] AppendCall(CallHistoryEntry entry) => WithLock(() =>
    {
        var history = ReadHistory();
        if (history.Any(call => call.Id == entry.Id))
            return OrderHistory(history);

        var updated = OrderHistory(history.Append(entry));
        Write(historyPath, updated);
        return updated;
    });

    internal SipContact[] SaveContact(SipContact contact) => WithLock(() =>
    {
        var contacts = ReadContacts().ToList();
        int index = contacts.FindIndex(current => current.Id == contact.Id);
        if (index >= 0)
            contacts[index] = contact;
        else
            contacts.Add(contact);

        var updated = OrderContacts(contacts);
        Write(contactsPath, updated);
        return updated;
    });

    internal SipContact[] RemoveContact(Guid id) => WithLock(() =>
    {
        var contacts = ReadContacts();
        var updated = OrderContacts(contacts.Where(contact => contact.Id != id));
        if (updated.Length != contacts.Length)
            Write(contactsPath, updated);
        return updated;
    });

    private CallHistoryEntry[] ReadHistory() => Read<CallHistoryEntry>(historyPath,
        entry => entry.Id != Guid.Empty && entry.Peer is not null && Enum.IsDefined(entry.Kind));

    private SipContact[] ReadContacts() => Read<SipContact>(contactsPath,
        contact => contact.Id != Guid.Empty && !string.IsNullOrWhiteSpace(contact.Name) && !string.IsNullOrWhiteSpace(contact.Destination));

    private static CallHistoryEntry[] OrderHistory(IEnumerable<CallHistoryEntry> history) =>
        history.OrderByDescending(entry => entry.StartedAt).ToArray();

    private static SipContact[] OrderContacts(IEnumerable<SipContact> contacts) =>
        contacts.OrderBy(contact => contact.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(contact => contact.Destination, StringComparer.OrdinalIgnoreCase).ToArray();

    private static T[] Read<T>(string path, Func<T, bool> isValid) where T : class
    {
        try
        {
            using var file = File.OpenRead(path);
            var items = JsonSerializer.Deserialize<T[]>(file);
            if (items is null || items.Any(item => item is null || !isValid(item)))
                throw new InvalidDataException("The saved phone data is invalid.");
            return items;
        }
        catch (FileNotFoundException)
        {
            return [];
        }
        catch (DirectoryNotFoundException)
        {
            return [];
        }
    }

    private void Write<T>(string path, T[] items)
    {
        Directory.CreateDirectory(directory);
        var temporaryPath = Path.Combine(directory, $"{Path.GetFileName(path)}-{Guid.NewGuid():N}.tmp");
        try
        {
            using (var file = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(file, items);
                file.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private T WithLock<T>(Func<T> work)
    {
        using var mutex = new Mutex(false, lockName);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromSeconds(3)))
                throw new IOException("The saved phone data is in use. Try again.");
        }
        catch (AbandonedMutexException)
        {
            // The operating system granted ownership after the previous process exited.
        }

        try
        {
            return work();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}
