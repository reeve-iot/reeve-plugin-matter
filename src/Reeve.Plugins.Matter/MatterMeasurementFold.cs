namespace Reeve.Plugins.Matter;

internal static class MatterMeasurementFold
{
    internal enum Role { Other, Thermostat, Measurement }

    internal readonly record struct Endpoint(ushort EndpointId, Role Role, bool Humidity);

    public static Role Classify(
        bool mapsToClimate, bool bridged, bool hasManufacturerClusters, IReadOnlyCollection<uint> functionalClusters)
    {
        if (bridged) return Role.Other;
        if (mapsToClimate) return Role.Thermostat;
        if (hasManufacturerClusters || functionalClusters.Count == 0) return Role.Other;
        return functionalClusters.All(c => c is MatterClusterMapper.ClusterTemperatureMeasurement
            or MatterClusterMapper.ClusterRelativeHumidityMeasurement)
            ? Role.Measurement
            : Role.Other;
    }

    public static StoredMeasurementFold? Decide(bool bridgeSeen, IReadOnlyCollection<Endpoint> endpoints)
    {
        if (bridgeSeen) return null;
        var thermostats = endpoints.Where(e => e.Role == Role.Thermostat).ToList();
        if (thermostats.Count != 1 || thermostats[0].Humidity) return null;

        var measurements = endpoints.Where(e => e.Role == Role.Measurement).ToList();
        var humidity = measurements.Where(e => e.Humidity).ToList();
        if (humidity.Count != 1) return null;

        return new StoredMeasurementFold(
            thermostats[0].EndpointId, measurements.Select(e => e.EndpointId).Order().ToArray(), humidity[0].EndpointId);
    }
}
