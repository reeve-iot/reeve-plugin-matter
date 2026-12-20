using System.Text.Json;
using System.Text.Json.Serialization;
using Reeve.Adapters.Protocol;
using Reeve.Matter.Protocol;
using Reeve.Plugins.Matter.VendorPacks;

namespace Reeve.Plugins.Matter;

[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(IReadOnlyDictionary<uint, string>))]
[JsonSerializable(typeof(MatterClusterSubscribeEvent))]
[JsonSerializable(typeof(MatterSharingCodeReadState))]
[JsonSerializable(typeof(Reeve.PluginAbstractions.TypedDiscoveredDevice))]
[JsonSerializable(typeof(VendorBindingEngine.StructureHashInput))]
internal sealed partial class MatterPluginJson : JsonSerializerContext { }

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AdapterHealthMessage))]
[JsonSerializable(typeof(MatterObservationCheckpointState))]
[JsonSerializable(typeof(HashSet<ulong>))]
[JsonSerializable(typeof(MatterSessionHealthSnapshot))]
internal sealed partial class MatterPluginWireJson : JsonSerializerContext { }
