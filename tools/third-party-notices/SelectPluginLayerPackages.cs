#nullable enable

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.Build.Framework;

public sealed class ReeveSelectPluginLayerPackages : Microsoft.Build.Utilities.Task
{
    [Required]
    public string ProjectAssetsFile { get; set; } = "";

    [Required]
    public string TargetFramework { get; set; } = "";

    [Required]
    public string[] HostSharedAssemblies { get; set; } = Array.Empty<string>();

    [Output]
    public string[] LayerPackages { get; set; } = Array.Empty<string>();

    public override bool Execute()
    {
        var shared = new HashSet<string>(HostSharedAssemblies.Select(n => n.Trim()).Where(n => n.Length > 0 && !n.StartsWith("#", StringComparison.Ordinal)), StringComparer.OrdinalIgnoreCase);
        if (shared.Count == 0)
        {
            return Fail("the host-shared assembly list is empty, so the packages the plugin layer keeps cannot be told apart from those pack strips.");
        }

        try
        {
            return Select(new Json(File.ReadAllText(ProjectAssetsFile)).Read() as Obj, shared);
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException or IOException or UnauthorizedAccessException)
        {
            return Fail($"{ProjectAssetsFile} does not have the expected project.assets.json shape ({ex.Message}).");
        }
    }

    private bool Select(Obj? assets, HashSet<string> shared)
    {
        if (assets?.Get("targets") is not Obj targets || targets.Get(TargetFramework) is not Obj target)
        {
            return Fail($"{ProjectAssetsFile} has no target for {TargetFramework}.");
        }

        var keysByName = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in target.Keys)
        {
            var name = NameOf(key);
            if (!keysByName.ContainsKey(name))
            {
                keysByName.Add(name, key);
            }
        }

        var barriers = new HashSet<string>(target.Keys.Where(key => target.Get(key) is Obj library && OwnsSharedAssembly(library, shared)), StringComparer.Ordinal);
        if (barriers.Count == 0)
        {
            return Fail("no host-shared package is visible in the assets file, so the strip would be a silent no-op.");
        }

        if ((assets.Get("projectFileDependencyGroups") as Obj)?.Get(TargetFramework) is not List<object?> direct)
        {
            return Fail($"{ProjectAssetsFile} lists no direct dependencies of the project for {TargetFramework}.");
        }

        var live = new HashSet<string>(StringComparer.Ordinal);
        var queue = new Queue<string>();
        var resolved = 0;
        foreach (var entry in direct.OfType<string>())
        {
            var name = entry.Split(' ')[0];
            if (keysByName.ContainsKey(name))
            {
                resolved++;
            }

            Visit(name, keysByName, barriers, live, queue);
        }

        if (resolved == 0)
        {
            return Fail($"none of the project's direct dependencies is in the {TargetFramework} target, so the project does not appear in its own graph.");
        }

        while (queue.Count > 0)
        {
            if ((target.Get(queue.Dequeue()) as Obj)?.Get("dependencies") is not Obj dependencies)
            {
                continue;
            }

            foreach (var name in dependencies.Keys)
            {
                Visit(name, keysByName, barriers, live, queue);
            }
        }

        LayerPackages = live.Select(NameOf).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        return true;
    }

    private static void Visit(string name, Dictionary<string, string> keysByName, HashSet<string> barriers, HashSet<string> live, Queue<string> queue)
    {
        if (keysByName.TryGetValue(name, out var key) && !barriers.Contains(key) && live.Add(key))
        {
            queue.Enqueue(key);
        }
    }

    private static readonly string[] LibraryAssemblySections = ["runtime", "native"];

    private static bool OwnsSharedAssembly(Obj library, HashSet<string> shared) =>
        LibraryAssemblySections
            .Select(section => library.Get(section) as Obj)
            .Where(files => files != null)
            .SelectMany(files => files!.Keys)
            .Select(file => Path.GetFileName(file))
            .Any(file => file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && shared.Contains(Path.GetFileNameWithoutExtension(file)));

    private static string NameOf(string key) => key.Split('/')[0];

    private bool Fail(string message)
    {
        Log.LogError(null, "REEVE0010", null, null, 0, 0, 0, 0, "Third-party notices: " + message);
        return false;
    }

    private sealed class Obj
    {
        private readonly List<KeyValuePair<string, object?>> _members = new List<KeyValuePair<string, object?>>();

        public IEnumerable<string> Keys => _members.Select(m => m.Key);

        public void Add(string key, object? value) => _members.Add(new KeyValuePair<string, object?>(key, value));

        public object? Get(string key) => _members.Where(m => m.Key == key).Select(m => m.Value).FirstOrDefault();
    }

    private sealed class Json
    {
        private readonly string _text;
        private int _position;

        public Json(string text) => _text = text;

        public object? Read()
        {
            var value = Value();
            Skip();
            if (_position != _text.Length)
            {
                throw new FormatException($"unexpected content at offset {_position}");
            }

            return value;
        }

        private object? Value()
        {
            Skip();
            switch (Peek())
            {
                case '{':
                    return Object();
                case '[':
                    return Array();
                case '"':
                    return String();
                default:
                    return Literal();
            }
        }

        private Obj Object()
        {
            var result = new Obj();
            _position++;
            Skip();
            if (Peek() == '}')
            {
                _position++;
                return result;
            }

            while (true)
            {
                Skip();
                var key = String();
                Skip();
                Expect(':');
                result.Add(key, Value());
                Skip();
                if (Take() == '}')
                {
                    return result;
                }

                _position--;
                Expect(',');
            }
        }

        private List<object?> Array()
        {
            var result = new List<object?>();
            _position++;
            Skip();
            if (Peek() == ']')
            {
                _position++;
                return result;
            }

            while (true)
            {
                result.Add(Value());
                Skip();
                if (Take() == ']')
                {
                    return result;
                }

                _position--;
                Expect(',');
            }
        }

        private string String()
        {
            Expect('"');
            var builder = new StringBuilder();
            while (true)
            {
                var c = Take();
                if (c == '"')
                {
                    return builder.ToString();
                }

                if (c != '\\')
                {
                    builder.Append(c);
                    continue;
                }

                var escape = Take();
                switch (escape)
                {
                    case 'n': builder.Append('\n'); break;
                    case 't': builder.Append('\t'); break;
                    case 'r': builder.Append('\r'); break;
                    case 'b': builder.Append('\b'); break;
                    case 'f': builder.Append('\f'); break;
                    case 'u':
                        builder.Append((char)Convert.ToInt32(_text.Substring(_position, 4), 16));
                        _position += 4;
                        break;
                    default: builder.Append(escape); break;
                }
            }
        }

        private object? Literal()
        {
            var start = _position;
            while (_position < _text.Length && ",]} \t\r\n".IndexOf(_text[_position]) < 0)
            {
                _position++;
            }

            var token = _text.Substring(start, _position - start);
            if (token == "true" || token == "false" || token == "null" || double.TryParse(token, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _))
            {
                return token;
            }

            throw new FormatException($"unexpected token at offset {start}");
        }

        private void Skip()
        {
            while (_position < _text.Length && char.IsWhiteSpace(_text[_position]))
            {
                _position++;
            }
        }

        private char Peek() => _position < _text.Length ? _text[_position] : throw new FormatException("unexpected end of file");

        private char Take()
        {
            var c = Peek();
            _position++;
            return c;
        }

        private void Expect(char expected)
        {
            if (Take() != expected)
            {
                throw new FormatException($"expected '{expected}' at offset {_position - 1}");
            }
        }
    }
}
