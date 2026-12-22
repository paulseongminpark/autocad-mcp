namespace AutocadMcp.Host;

public static class Tools
{
    public static readonly Tool[] All =
    [
        .. Status.Tools, .. Reading.Tools, .. Querying.Tools, .. Registry.Tools, .. RegistrySync.Tools, .. Patching.Tools,
        .. Comparing.Tools, .. Picturing.Tools, .. Operating.Tools, .. Membership.Tools, .. Templates.Tools
    ];

    public static Tool? Find(string name) => Array.Find(All, t => t.Name == name);
}
