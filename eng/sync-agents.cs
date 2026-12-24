// Generates the files that Codex and GitHub Copilot read from the Claude Code setup, which is the only source.
//
//   dotnet run eng/sync-agents.cs             write the files
//   dotnet run eng/sync-agents.cs -- --check  change nothing, and fail if a file is out of date
//
//   .claude/CLAUDE.md   ->  AGENTS.md            Codex and Copilot, including Visual Studio 18.12 and later
//   .claude/skills/     ->  .agents/skills/      Codex. Copilot reads .claude/skills itself
//   .mcp.json           ->  .codex/config.toml   Codex
//                       ->  .vscode/mcp.json     Copilot in Visual Studio and VS Code
#:property PublishAot=false

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

const string Command = "dotnet run eng/sync-agents.cs";
const string SkillsTarget = ".agents/skills";

var check = args.Contains("--check");
var root = FindRoot();
var utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
var expected = new SortedDictionary<string, string>(StringComparer.Ordinal)
{
    ["AGENTS.md"] = AgentsMd(Read(".claude/CLAUDE.md")),
};

var skillsSource = Path.Combine(root, ".claude", "skills");
if (Directory.Exists(skillsSource))
{
    foreach (var file in Directory.EnumerateFiles(skillsSource, "*", SearchOption.AllDirectories))
    {
        var relative = Path.GetRelativePath(skillsSource, file).Replace('\\', '/');
        expected[$"{SkillsTarget}/{relative}"] = Read($".claude/skills/{relative}");
    }
}

var servers = JsonNode.Parse(Read(".mcp.json"))!["mcpServers"]!.AsObject();
expected[".codex/config.toml"] = CodexConfig(servers);
expected[".vscode/mcp.json"] = VsCodeConfig(servers);

var changes = new List<string>();
foreach (var (path, content) in expected)
{
    if (File.Exists(FullPath(path)) && Read(path) == content)
    {
        continue;
    }

    changes.Add(path);
    if (!check)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FullPath(path))!);
        File.WriteAllText(FullPath(path), content, utf8);
    }
}

// A skill that was renamed or removed must not live on in the copy.
if (Directory.Exists(FullPath(SkillsTarget)))
{
    foreach (var file in Directory.GetFiles(FullPath(SkillsTarget), "*", SearchOption.AllDirectories))
    {
        var path = Path.GetRelativePath(root, file).Replace('\\', '/');
        if (expected.ContainsKey(path))
        {
            continue;
        }

        changes.Add($"{path} (no longer in .claude/skills)");
        if (!check)
        {
            File.Delete(file);
        }
    }
}

if (changes.Count == 0)
{
    Console.WriteLine("The Codex and Copilot files match the Claude setup.");
    return 0;
}

Console.WriteLine(check ? "Out of date:" : "Updated:");
changes.ForEach(change => Console.WriteLine($"  {change}"));
if (!check)
{
    return 0;
}

Console.Error.WriteLine($"Edit the Claude files, not these copies. Then run '{Command}' and commit the result.");
return 1;

string FullPath(string path) => Path.Combine(root, path);

string Read(string path) => File.ReadAllText(FullPath(path)).ReplaceLineEndings("\n");

static string FindRoot([CallerFilePath] string script = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(script)!, ".."));

static string AgentsMd(string claudeMd)
{
    // Links in CLAUDE.md start from .claude/, links in AGENTS.md from the repository root.
    var text = Regex.Replace(
        claudeMd,
        @"\]\((?![a-z]+:|[#/])(?<path>[^)\s]+)\)",
        link =>
        {
            var path = link.Groups["path"].Value;
            return path.StartsWith("../", StringComparison.Ordinal) ? $"]({path[3..]})" : $"](.claude/{path})";
        });

    return $"<!-- Generated from .claude/CLAUDE.md. Edit that file, then run: {Command} -->\n\n{text}";
}

static string CodexConfig(JsonObject servers)
{
    var toml = new List<string>
    {
        $"# Generated from .mcp.json. Edit that file, then run: {Command}",
        "",
        "# Codex cuts off AGENTS.md after 32 KiB by default.",
        "project_doc_max_bytes = 131072",
    };

    foreach (var (name, node) in servers)
    {
        var server = node!.AsObject();
        if ((string?)server["type"] == "sse")
        {
            toml.Add("");
            toml.Add($"# {name} is left out, because Codex doesn't support SSE servers.");
            continue;
        }

        toml.Add("");
        toml.Add($"[mcp_servers.{name}]");
        if (server["url"] is { } url)
        {
            toml.Add($"url = {Toml((string)url!)}");
            AppendHeaders(toml, name, server["headers"]?.AsObject());
            continue;
        }

        toml.Add($"command = {Toml((string)server["command"]!)}");
        var arguments = server["args"]?.AsArray().Select(argument => Toml(FromRoot((string)argument!))) ?? [];
        toml.Add($"args = [{string.Join(", ", arguments)}]");

        if (server["env"]?.AsObject() is { Count: > 0 } environment)
        {
            var pairs = environment.Select(pair => $"{Toml(pair.Key)} = {Toml(NoVariable(name, (string)pair.Value!))}");
            toml.Add($"env = {{ {string.Join(", ", pairs)} }}");
        }
    }

    return string.Join("\n", toml) + "\n";
}

static void AppendHeaders(List<string> toml, string server, JsonObject? headers)
{
    foreach (var (header, node) in headers ?? [])
    {
        var value = (string)node!;
        var bearer = Regex.Match(value, @"^Bearer \$\{(?<name>\w+)\}$");
        if (header == "Authorization" && bearer.Success)
        {
            toml.Add($"bearer_token_env_var = {Toml(bearer.Groups["name"].Value)}");
            continue;
        }

        toml.Add($"http_headers.{Toml(header)} = {Toml(NoVariable(server, value))}");
    }
}

static string VsCodeConfig(JsonObject servers)
{
    var converted = new JsonObject();
    foreach (var (name, node) in servers)
    {
        var server = node!.DeepClone().AsObject();
        if (server["args"]?.AsArray() is { } arguments)
        {
            server["args"] = new JsonArray([.. arguments.Select(argument => (JsonNode)FromRoot((string)argument!))]);
        }

        foreach (var section in new[] { "headers", "env" })
        {
            if (server[section]?.AsObject() is { } values)
            {
                server[section] = new JsonObject(values.Select(pair => KeyValuePair.Create(
                    pair.Key,
                    (JsonNode?)Regex.Replace((string)pair.Value!, @"\$\{(\w+)\}", "${env:$1}"))));
            }
        }

        converted[name] = server;
    }

    var options = new JsonSerializerOptions
    {
        WriteIndented = true,
        NewLine = "\n",
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    // No "generated" note here: JSON has no comments, and not every reader accepts them.
    return new JsonObject { ["servers"] = converted }.ToJsonString(options) + "\n";
}

// Only Claude Code knows CLAUDE_PROJECT_DIR. The other tools start servers in the repository root.
static string FromRoot(string argument) => argument.Replace("${CLAUDE_PROJECT_DIR:-.}/", "", StringComparison.Ordinal);

// Codex passes ${NAME} on as text, so fail here instead of generating a server that can't sign in.
static string NoVariable(string server, string value) =>
    value.Contains("${", StringComparison.Ordinal)
        ? throw new NotSupportedException($"Teach eng/sync-agents.cs how Codex should read '{value}' for the server '{server}'.")
        : value;

static string Toml(string value) => JsonSerializer.Serialize(value, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
