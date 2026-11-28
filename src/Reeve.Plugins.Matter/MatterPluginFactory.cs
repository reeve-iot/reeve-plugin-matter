using Reeve.PluginAbstractions;
using Reeve.PluginAbstractions.Configuration;
using Reeve.PluginAbstractions.Repairs;

namespace Reeve.Plugins.Matter;

public sealed class MatterPluginFactory : IPluginFactory, IRepairFlowFactory
{
    private MatterPlugin? _livePlugin;

    public string PluginTypeId => "matter";
    public string DisplayName => "Matter";
    public string Description =>
        "Integrates with Matter devices over Wi-Fi, Ethernet and Thread, using your own Thread border router for Thread. " +
        "Commissions Matter devices, maps clusters to typed devices, and manages the Matter fabric.";
    public PluginCategory Category => PluginCategory.InputOutput;

    public IReadOnlyCollection<PluginConfigField> ConfigurationSchema =>
    [
        new PluginConfigField(
            "VendorPackSources",
            "Vendor pack sources",
            PluginConfigFieldType.LargeText,
            Required: false,
            Sensitive: true,
            DefaultValue: "",
            Description: "One vendor pack manifest URL per line (http:// or https://; lines starting with # are "
                         + "ignored). A pack teaches the plugin a manufacturer's own clusters and maps them onto "
                         + "canonical fields; nothing vendor-specific ships in the plugin. See https://github.com/reeve-iot/reeve-plugin-matter/blob/main/docs/reference/vendor-packs.md."),
    ];

    public IReevePlugin Create(Guid instanceId, IReadOnlyDictionary<string, string> config, IPluginHostServices host)
    {
        var plugin = new MatterPlugin(instanceId, config, host);
        _livePlugin = plugin;
        return plugin;
    }

    public IReadOnlyCollection<IRepairFlow> RepairFlows
    {
        get
        {
            if (_livePlugin is null) return [];
            return new MatterRepairFlows(_livePlugin).RepairFlows;
        }
    }
}
