using CloudCorePcCare;

internal static class SecurityAuditChecks
{
    public static void Run()
    {
        Verify("""{"Source":"History","Monitoring":true,"Count":0,"Names":[]}""", ScanState.Complete);
        Verify("""{"Source":"History","Monitoring":false,"Count":0,"Names":[]}""", ScanState.Partial);
        Verify("""{"Source":"Events","Monitoring":false,"Count":0,"Names":[]}""", ScanState.Partial);
        Verify("""{"Source":"Events","Monitoring":false,"Count":3,"Names":["Test detection"]}""", ScanState.Partial);
        Verify("""{"Source":"History","Monitoring":false,"Count":1,"Names":["Test threat"]}""", ScanState.Attention);
        Verify("invalid data", ScanState.Unavailable);
        Verify("""{"Source":"Unknown","Monitoring":false,"Count":0,"Names":[]}""", ScanState.Unavailable);
    }

    private static void Verify(string json, ScanState expected)
    {
        var reading = SecurityAudit.ParseThreatReport(json);
        if (reading.Area != ScanArea.SpywareThreats || reading.State != expected)
            throw new InvalidOperationException($"Unexpected Defender reading: {reading.Area}, {reading.State}. Expected {expected}.");
    }
}
