namespace Reeve.Plugins.Matter.VendorPacks;

public enum VendorPackIssueLevel
{
    Fetch, Manifest, ZapFile, Cluster, Element, Binding, Profile, AdapterLoad, RuntimeCommand, RuntimeState, Source, Registry,
}

public sealed record VendorPackIssue(VendorPackIssueLevel Level, string Pack, string Locator, string Message)
{
    public override string ToString() => $"[{Level}] {Pack}: {Locator} — {Message}";
}
