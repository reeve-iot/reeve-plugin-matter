using System.Text.Json;
using AwesomeAssertions;
using Microsoft.Build.Framework;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class SelectPluginLayerPackagesTests : IDisposable
{
    private const string Tfm = "net11.0";

    private readonly string _directory = Directory.CreateTempSubdirectory("select-layer-packages").FullName;
    private readonly RecordingBuildEngine _engine = new();

    public void Dispose() => Directory.Delete(_directory, true);

    [Fact]
    public void Package_reachable_only_through_a_host_shared_package_is_dropped()
    {
        var assets = Assets(
            direct: ["Reeve.PluginAbstractions", "Cast.Lib"],
            new Lib("Reeve.PluginAbstractions/8.0.0", ["Hidden.Pkg"], ["lib/net11.0/Reeve.PluginAbstractions.dll"]),
            new Lib("Hidden.Pkg/1.0.0", [], ["lib/net11.0/Hidden.Pkg.dll"]),
            new Lib("Cast.Lib/2.0.0", [], ["lib/net11.0/Cast.Lib.dll"]));

        var result = Run(assets, "Reeve.PluginAbstractions");

        result.Should().BeEquivalentTo("Cast.Lib");
    }

    [Fact]
    public void Package_also_reachable_through_a_non_host_shared_path_is_kept()
    {
        var assets = Assets(
            direct: ["Reeve.PluginAbstractions", "Cast.Lib"],
            new Lib("Reeve.PluginAbstractions/8.0.0", ["Hidden.Pkg"], ["lib/net11.0/Reeve.PluginAbstractions.dll"]),
            new Lib("Hidden.Pkg/1.0.0", ["Deep.Pkg"], ["lib/net11.0/Hidden.Pkg.dll"]),
            new Lib("Deep.Pkg/1.0.0", [], ["lib/net11.0/Deep.Pkg.dll"]),
            new Lib("Cast.Lib/2.0.0", ["Hidden.Pkg"], ["lib/net11.0/Cast.Lib.dll"]));

        var result = Run(assets, "Reeve.PluginAbstractions");

        result.Should().BeEquivalentTo("Cast.Lib", "Hidden.Pkg", "Deep.Pkg");
    }

    [Fact]
    public void Edge_whose_id_differs_only_in_case_is_matched_and_reported_with_the_library_casing()
    {
        var assets = Assets(
            direct: ["reeve.pluginabstractions", "cast.lib"],
            new Lib("Reeve.PluginAbstractions/8.0.0", ["hidden.pkg"], ["lib/net11.0/Reeve.PluginAbstractions.dll"]),
            new Lib("Hidden.Pkg/1.0.0", [], ["lib/net11.0/Hidden.Pkg.dll"]),
            new Lib("Cast.Lib/2.0.0", ["OPEN.API"], ["lib/net11.0/Cast.Lib.dll"]),
            new Lib("Open.Api/1.0.0", [], ["lib/net11.0/Open.Api.dll"]));

        var result = Run(assets, "REEVE.PLUGINABSTRACTIONS");

        result.Should().BeEquivalentTo("Cast.Lib", "Open.Api");
    }

    [Fact]
    public void Native_dll_of_a_host_shared_name_makes_its_package_a_barrier()
    {
        var assets = Assets(
            direct: ["Shared.Native", "Cast.Lib"],
            new Lib("Shared.Native/1.0.0", ["Hidden.Pkg"], [], ["runtimes/win-x64/native/Shared.Native.dll"]),
            new Lib("Hidden.Pkg/1.0.0", [], ["lib/net11.0/Hidden.Pkg.dll"]),
            new Lib("Cast.Lib/2.0.0", [], ["lib/net11.0/Cast.Lib.dll"]));

        var result = Run(assets, "Shared.Native");

        result.Should().BeEquivalentTo("Cast.Lib");
    }

    [Fact]
    public void Plugin_whose_direct_dependencies_are_all_host_shared_selects_nothing()
    {
        var assets = Assets(
            direct: ["Reeve.PluginAbstractions"],
            new Lib("Reeve.PluginAbstractions/8.0.0", ["Hidden.Pkg"], ["lib/net11.0/Reeve.PluginAbstractions.dll"]),
            new Lib("Hidden.Pkg/1.0.0", [], ["lib/net11.0/Hidden.Pkg.dll"]));

        var result = Run(assets, "Reeve.PluginAbstractions");

        result.Should().BeEmpty();
    }

    [Fact]
    public void Indented_assets_file_with_literals_and_string_escapes_is_parsed_and_selected()
    {
        var assets = """
            {
              "version": 3,
              "targets": {
                "net11.0": {
                  "Reeve.PluginAbstractions/8.0.0": {
                    "type": "package",
                    "autoReferenced": true,
                    "frameworkAssemblies": null,
                    "dependencies": { "Hidden.Pkg": "1.0.0" },
                    "runtime": { "lib/net11.0/Reeve.PluginAbstractions.dll": { "related": "\\a \"q\" \u00e9 é" } }
                  },
                  "Hidden.Pkg/1.0.0": {
                    "type": "package",
                    "optional": false,
                    "runtime": { "lib/net11.0/Hidden.Pkg.dll": {} }
                  },
                  "Cast.Lib/2.5.1": {
                    "type": "package",
                    "dependencies": { "Deep\u002ePkg": "1.0.0", "Café.Lib": "1.0.0" },
                    "runtime": { "lib/net11.0/Cast.Lib.dll": {} }
                  },
                  "Café.Lib/1.0.0": {
                    "type": "package",
                    "runtime": { "lib/net11.0/Caf\u00e9.Lib.dll": {} }
                  },
                  "Odd\"\\Pkg/1.0.0": {
                    "type": "package",
                    "runtime": { "lib/net11.0/Odd.Pkg.dll": {} }
                  },
                  "Deep.Pkg/1.0.0": {
                    "type": "package",
                    "runtime": { "lib/net11.0/Deep.Pkg.dll": {} }
                  }
                }
              },
              "projectFileDependencyGroups": {
                "net11.0": [
                  "Reeve.PluginAbstractions >= 8.0.0",
                  "Cast.Lib >= 2.5.1",
                  "Odd\"\\Pkg >= 1.0.0"
                ]
              }
            }
            """;

        var result = Run(assets, "Reeve.PluginAbstractions");

        result.Should().BeEquivalentTo("Cast.Lib", "Deep.Pkg", "Café.Lib", "Odd\"\\Pkg");
    }

    [Fact]
    public void Project_that_lists_no_direct_dependencies_for_the_target_fails()
    {
        var assets = Assets(
            direct: null,
            new Lib("Reeve.PluginAbstractions/8.0.0", [], ["lib/net11.0/Reeve.PluginAbstractions.dll"]));

        var ok = Execute(assets, out _, "Reeve.PluginAbstractions");

        ok.Should().BeFalse();
        _engine.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Project_whose_direct_dependencies_are_missing_from_the_target_fails()
    {
        var assets = Assets(
            direct: ["Absent.Pkg"],
            new Lib("Reeve.PluginAbstractions/8.0.0", [], ["lib/net11.0/Reeve.PluginAbstractions.dll"]));

        var ok = Execute(assets, out _, "Reeve.PluginAbstractions");

        ok.Should().BeFalse();
        _engine.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Graph_with_no_host_shared_package_fails_instead_of_stripping_nothing()
    {
        var assets = Assets(
            direct: ["Cast.Lib"],
            new Lib("Cast.Lib/2.0.0", [], ["lib/net11.0/Cast.Lib.dll"]));

        var ok = Execute(assets, out _, "Reeve.PluginAbstractions");

        ok.Should().BeFalse();
        _engine.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Target_framework_with_no_matching_target_fails()
    {
        var assets = Assets(
            direct: ["Reeve.PluginAbstractions"],
            new Lib("Reeve.PluginAbstractions/8.0.0", [], ["lib/net11.0/Reeve.PluginAbstractions.dll"]));

        var ok = Execute(assets, "net10.0", out _, "Reeve.PluginAbstractions");

        ok.Should().BeFalse();
        _engine.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Target_is_chosen_by_framework_not_by_size()
    {
        var assets = JsonSerializer.Serialize(new
        {
            targets = new Dictionary<string, object>
            {
                [Tfm] = Target(new Lib("Reeve.PluginAbstractions/8.0.0", [], ["lib/net11.0/Reeve.PluginAbstractions.dll"]), new Lib("Small.Pkg/1.0.0", [], ["lib/net11.0/Small.Pkg.dll"])),
                [$"{Tfm}/linux-x64"] = Target(
                    new Lib("Reeve.PluginAbstractions/8.0.0", [], ["lib/net11.0/Reeve.PluginAbstractions.dll"]),
                    new Lib("Small.Pkg/1.0.0", [], ["lib/net11.0/Small.Pkg.dll"]),
                    new Lib("Big.Pkg/1.0.0", [], ["lib/net11.0/Big.Pkg.dll"])),
            },
            projectFileDependencyGroups = new Dictionary<string, string[]> { [Tfm] = ["Reeve.PluginAbstractions >= 8.0.0", "Small.Pkg >= 1.0.0", "Big.Pkg >= 1.0.0"] },
        });

        var result = Run(assets, "Reeve.PluginAbstractions");

        result.Should().BeEquivalentTo("Small.Pkg");
    }

    [Fact]
    public void Empty_host_shared_list_fails()
    {
        var assets = Assets(
            direct: ["Reeve.PluginAbstractions"],
            new Lib("Reeve.PluginAbstractions/8.0.0", [], ["lib/net11.0/Reeve.PluginAbstractions.dll"]));

        var ok = Execute(assets, out _, "# nothing", " ");

        ok.Should().BeFalse();
        _engine.Errors.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("{}")]
    [InlineData("{\"targets\":[]}")]
    public void Assets_file_of_an_unexpected_shape_fails(string content)
    {
        var ok = Execute(content, out _, "Reeve.PluginAbstractions");

        ok.Should().BeFalse();
        _engine.Errors.Should().NotBeEmpty();
    }

    [Fact]
    public void Missing_assets_file_fails()
    {
        var task = new ReeveSelectPluginLayerPackages
        {
            BuildEngine = _engine,
            ProjectAssetsFile = Path.Combine(_directory, "absent.json"),
            TargetFramework = Tfm,
            HostSharedAssemblies = ["Reeve.PluginAbstractions"],
        };

        task.Execute().Should().BeFalse();
        _engine.Errors.Should().NotBeEmpty();
    }

    private string[] Run(string assets, params string[] shared)
    {
        Execute(assets, Tfm, out var result, shared).Should().BeTrue(string.Join("; ", _engine.Errors));
        return result;
    }

    private bool Execute(string assets, out string[] result, params string[] shared) => Execute(assets, Tfm, out result, shared);

    private bool Execute(string assets, string framework, out string[] result, params string[] shared)
    {
        var file = Path.Combine(_directory, "project.assets.json");
        File.WriteAllText(file, assets);
        var task = new ReeveSelectPluginLayerPackages
        {
            BuildEngine = _engine,
            ProjectAssetsFile = file,
            TargetFramework = framework,
            HostSharedAssemblies = shared,
        };
        var ok = task.Execute();
        result = task.LayerPackages;
        return ok;
    }

    private static string Assets(string[]? direct, params Lib[] libraries) =>
        JsonSerializer.Serialize(new
        {
            targets = new Dictionary<string, object> { [Tfm] = Target(libraries) },
            projectFileDependencyGroups = direct is null
                ? new Dictionary<string, string[]>()
                : new Dictionary<string, string[]> { [Tfm] = direct.Select(d => $"{d} >= 1.0.0").ToArray() },
        });

    private static Dictionary<string, object> Target(params Lib[] libraries) =>
        libraries.ToDictionary(
            l => l.Key,
            l => (object)new Dictionary<string, object>
            {
                ["type"] = "package",
                ["dependencies"] = l.Dependencies.ToDictionary(d => d, _ => "1.0.0"),
                ["runtime"] = l.Runtime.ToDictionary(f => f, _ => new object()),
                ["native"] = (l.Native ?? []).ToDictionary(f => f, _ => new object()),
            });

    private sealed record Lib(string Key, string[] Dependencies, string[] Runtime, string[]? Native = null);

    private sealed class RecordingBuildEngine : IBuildEngine
    {
        public List<string> Errors { get; } = [];

        public bool ContinueOnError => false;

        public int LineNumberOfTaskNode => 0;

        public int ColumnNumberOfTaskNode => 0;

        public string ProjectFileOfTaskNode => "";

        public void LogErrorEvent(BuildErrorEventArgs e) => Errors.Add(e.Message ?? "");

        public void LogWarningEvent(BuildWarningEventArgs e)
        {
        }

        public void LogMessageEvent(BuildMessageEventArgs e)
        {
        }

        public void LogCustomEvent(CustomBuildEventArgs e)
        {
        }

        public bool BuildProjectFile(string projectFileName, string[] targetNames, System.Collections.IDictionary globalProperties, System.Collections.IDictionary targetOutputs) => false;
    }
}
