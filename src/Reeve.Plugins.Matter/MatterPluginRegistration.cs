using Reeve.PluginAbstractions;

namespace Reeve.Plugins.Matter;

public sealed class MatterPluginRegistration : IPluginRegistration
{
    public IReadOnlyCollection<IPluginFactory> GetPluginFactories() =>
        [new MatterPluginFactory()];
}
