using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.Loader;
using Godot;

public partial class TestRunner : Node
{
    public override async void _Ready()
    {
        var hostClock = Stopwatch.StartNew();
        using var watchdog = new HeadlessTestWatchdog(GetTree(), stage =>
        {
            Console.Error.WriteLine($"FAIL: Test run timed out during {stage}.");
            GetTree().Quit(1);
        });
        try
        {
            string directory = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "DependencyDirectory").Value!;
            AssemblyLoadContext.GetLoadContext(typeof(TestRunner).Assembly)!.Resolving += (_, name) =>
            {
                string path = Path.Combine(directory, name.Name + ".dll");
                if (File.Exists(path)) return AssemblyLoadContext.GetLoadContext(typeof(TestRunner).Assembly)!
                    .LoadFromAssemblyPath(Path.GetFullPath(path));
                string bundle = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
                    .Single(attribute => attribute.Key == "RitsuLibDirectory").Value!;
                string target = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
                    .Single(attribute => attribute.Key == "RitsuLibTarget").Value!;
                foreach (string folder in new[] { Path.Combine(bundle, "compat", target), Path.Combine(bundle, "shared") })
                {
                    path = Path.Combine(folder, name.Name + ".dll");
                    if (File.Exists(path)) return AssemblyLoadContext.GetLoadContext(typeof(TestRunner).Assembly)!
                        .LoadFromAssemblyPath(Path.GetFullPath(path));
                }
                return null;
            };
            string pack = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "GameResourcePack").Value!;
            Console.WriteLine($"Test dependency directory: {Path.GetFullPath(directory)}");
            Console.WriteLine($"Test game resource pack: {Path.GetFullPath(pack)}");
            if (!ProjectSettings.LoadResourcePack(Path.GetFullPath(pack), replaceFiles: false))
            {
                throw new Exception("Cannot mount the selected game's resources for headless tests.");
            }
            string modPack = Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(attribute => attribute.Key == "ModResourcePack").Value!;
            string spineExtension = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(modPack)!, "../.local/spine.gdextension"));
            string spineLibrary = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(pack)!,
                "libspine_godot.windows.template_release.x86_64.dll")).Replace('\\', '/');
            Console.WriteLine($"Test Spine library: {spineLibrary}");
            if (!File.Exists(spineLibrary)) throw new Exception("Resource tests require the selected game's Spine library.");
            Directory.CreateDirectory(Path.GetDirectoryName(spineExtension)!);
            string spineConfiguration = $"""
                [configuration]
                entry_symbol = "spine_godot_library_init"
                compatibility_minimum = "4.5"
                [libraries]
                windows.debug.x86_64 = "{spineLibrary}"
                windows.release.x86_64 = "{spineLibrary}"
                """;
            if (!File.Exists(spineExtension) || File.ReadAllText(spineExtension) != spineConfiguration)
                File.WriteAllText(spineExtension, spineConfiguration);
            if (GDExtensionManager.LoadExtension(spineExtension) != GDExtensionManager.LoadStatus.Ok)
                throw new Exception("Cannot load the selected game's Spine extension for resource tests.");
            if (!ProjectSettings.LoadResourcePack(Path.GetFullPath(modPack), replaceFiles: false))
                throw new Exception("Build the AllMatters resource pack before running event tests.");
            var gameAssembly = Assembly.Load("sts2");
            MountStrippedScriptPaths(gameAssembly, Path.GetDirectoryName(spineExtension)!);
            Console.WriteLine($"Test loaded sts2: {gameAssembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion}; location={gameAssembly.Location}");
            bool initializationReported = false;
            int result = await HelloWorldTests.Run(OS.GetCmdlineUserArgs(), name =>
            {
                // Includes assembly loading, resource mounting and model injection before the first case.
                if (!initializationReported)
                {
                    initializationReported = true;
                    Console.Out.WriteLine($"TIMING init {hostClock.ElapsedMilliseconds}ms host-to-first-case");
                    Console.Out.Flush();
                }
                // Activation starts two isolated hosts; completed Holes starts three
                // sequential rounds of three endpoints. Each round is bounded to 50 seconds.
                // Knowledge completes twelve real enemy turns, including their native animations.
                // TestSubject observes two rooms, three native phases and both complete focus rings at two widths.
                watchdog.Renew(name, name == "Jigsaw recovery native load lobby event-holes-completed all" ? 180 :
                    name == "Jigsaw Knowledge two native owners naturally stagger all three curse rounds" ? 180 :
                    name is "Jigsaw TestSubject native layout roles=1" or "Jigsaw TestSubject native layout roles=4" ? 180 :
                    name == JigsawActivationTests.Name ? 120 : 60);
            });
            GetTree().Quit(result);
        }
        catch (Exception exception)
        {
            Console.Error.WriteLine(exception);
            GetTree().Quit(1);
        }
    }

    // The editor host opens the script files before resolving their types in sts2.dll.
    // Beta 0.115 stripped even the single newline that public exports for each script.
    private static void MountStrippedScriptPaths(Assembly game, string directory)
    {
        if (!Godot.FileAccess.FileExists("res://scenes/screens/feedback_screen/feedback_screen.tscn"))
            return;
        var paths = game.GetTypes().SelectMany(type => type.GetCustomAttributes<ScriptPathAttribute>(false))
            .Select(attribute => attribute.Path)
            .Where(path => path.StartsWith("res://", StringComparison.Ordinal) && path.EndsWith(".cs", StringComparison.Ordinal))
            .Distinct().ToArray();
        if (paths.Length == 0 || paths.Any(Godot.FileAccess.FileExists))
            return;

        string pack = Path.Combine(directory, $"scripts-{game.ManifestModule.ModuleVersionId}.zip");
        if (!File.Exists(pack))
        {
            string temporary = $"{pack}.{System.Environment.ProcessId}";
            using (var archive = new ZipArchive(File.Create(temporary), ZipArchiveMode.Create))
            {
                foreach (string path in paths)
                {
                    using var entry = archive.CreateEntry(path["res://".Length..], CompressionLevel.NoCompression).Open();
                    entry.WriteByte((byte)'\n');
                }
            }
            // Network fixtures start multiple editor hosts against the same assembly.
            try { File.Move(temporary, pack); }
            catch (IOException) when (File.Exists(pack)) { File.Delete(temporary); }
        }
        if (!ProjectSettings.LoadResourcePack(pack, replaceFiles: false))
            throw new Exception($"Cannot mount the test script paths for {game.Location}.");
        Console.WriteLine($"Mounted {paths.Length} stripped script paths from {game.Location}.");
    }
}

internal sealed class HeadlessTestWatchdog : IDisposable
{
    private readonly SceneTreeTimer _timer;
    private readonly Action<string> _onTimeout;
    private string _stage = "host initialization";

    internal HeadlessTestWatchdog(SceneTree tree, Action<string> onTimeout, double seconds = 60)
    {
        _onTimeout = onTimeout;
        _timer = tree.CreateTimer(seconds);
        _timer.Timeout += Timeout;
    }

    internal void Renew(string stage, double seconds)
    {
        _stage = stage;
        _timer.TimeLeft = seconds;
    }

    private void Timeout() => _onTimeout(_stage);
    public void Dispose() => _timer.Timeout -= Timeout;
}
