namespace GarnetService.Configuration;

internal static class ServerDefaults
{
    public const string SectionName = "Garnet";
    public const string HostAddress = "127.0.0.1";
    public const int Port = 6379;
    public const string MemorySize = "256m";
    public const string IndexMemorySize = "16m";
    public const string IndexMaxMemorySize = "64m";
    public const string PageSize = "16m";
    public const string AofMemorySize = "64m";
    public const string AofPageSize = "32m";
    public const int NetworkConnectionLimit = 512;
    public const int CommitFrequencyMs = 1_000;
    public const int MinimumRemotePasswordLength = 32;
    public const int MaximumPasswordFileBytes = 4 * 1024;
    public const string SystemdCredentialName = "garnet-password";
}
