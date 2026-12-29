using System.Diagnostics;
using ContentExplorer.Core;
using ContentExplorer.Core.Logging;
using ContentExplorer.Core.Platform;
using ContentExplorer.Core.Settings;
using Mutagen.Bethesda.Plugins;

namespace ContentExplorer.Tests;

/// <summary>Sets what the stand-in for Spriggit's program does, for one test.</summary>
internal sealed class StandIn : IDisposable
{
    public static readonly string Program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "SpriggitStandIn.exe" : "SpriggitStandIn");
    readonly string notes;

    /// <param name="how">what goes wrong: "fail", "nothing" (it writes nothing), "wait" (until it is stopped), or ""</param>
    public StandIn(string dir, string how = "")
    {
        notes = Path.Combine(dir, "standin-notes.txt");
        Environment.SetEnvironmentVariable("SPRIGGIT_STANDIN_NOTES", notes);
        How(how);
    }

    public static void How(string how) => Environment.SetEnvironmentVariable("SPRIGGIT_STANDIN", how);

    /// <summary>The folder it ran in, then its arguments; none when it wasn't started.</summary>
    public string[] Started => File.Exists(notes) ? File.ReadAllLines(notes) : [];

    /// <summary>The waiting stand-in and the program it started.</summary>
    public async Task<Process[]> Waiting()
    {
        for (var clock = Stopwatch.StartNew(); !File.Exists(notes + ".pids"); await Task.Delay(20))
            Assert.True(clock.Elapsed < TimeSpan.FromSeconds(30), "the stand-in didn't start");
        var running = File.ReadAllText(notes + ".pids").Split(' ').Select(id => Process.GetProcessById(int.Parse(id))).ToArray();
        File.Delete(notes + ".pids");
        return running;
    }

    public static string[] TempFolders() => Directory.GetDirectories(Path.GetTempPath(), "content-explorer-*");

    public void Dispose()
    {
        How("");
        Environment.SetEnvironmentVariable("SPRIGGIT_STANDIN_NOTES", null);
    }
}

/// <summary>Spriggit export and open in Core, with a stand-in for Spriggit's program, on made-up plugins.</summary>
public sealed class SpriggitTests
{
    // characters a shell would act on, in a name both systems allow
    const string OddName = "out & echo %PATH% $(id) 'x' ;y";

    static string Folder(SessionTests.Order order, string name = OddName) => Directory.CreateDirectory(Path.Combine(order.Dir, name)).FullName;

    static int Export(ContentSession session, string plugin, string folder, CancellationToken cancel = default) =>
        Spriggit.Export(StandIn.Program, Spriggit.Yaml, "0.41.0", session, session.Plugins.ToList().IndexOf(plugin), folder, null, cancel);

    static ContentSession Open(SessionTests.Order order, string folder, CancellationToken cancel = default) =>
        Spriggit.Open(StandIn.Program, Spriggit.Read(folder, out _)!, folder, new() { DataDir = order.Data }, null, null, cancel);

    [Fact]
    public void An_exported_plugin_opens_again_with_the_same_records_and_its_temp_folder_goes()
    {
        using var order = new SessionTests.Order();
        using var standIn = new StandIn(order.Dir);
        var folder = Folder(order);
        List<FormKey> records;
        using (var session = order.Open())
        {
            Assert.Equal(2, Export(session, "SePatch.esm", folder));
            records = session.Index.In(3).Select(r => r.Entry.FormKey).ToList();
        }
        Assert.Equal([Path.GetDirectoryName(StandIn.Program)!, "serialize", "-i", order.PluginFile("SePatch.esm"), "-o", folder, "-g", "Starfield",
            "-p", "Spriggit.Yaml.Starfield", "-v", "0.41.0", "-d", order.Data], standIn.Started);

        Assert.Equal(new SpriggitFolder("Spriggit.Yaml.Starfield", "0.41.0", "SePatch.esm"), Spriggit.Read(folder, out var why));
        Assert.Null(why);
        order.Change("SePatch.esm", "Se_LightRenamed", fields => fields.Where(f => f.Type != "EDID")); // the rebuilt one is read, not this
        var before = StandIn.TempFolders();
        using var opened = Open(order, folder);
        var temp = Assert.Single(StandIn.TempFolders().Except(before));
        Assert.Equal(["deserialize", "-i", folder, "-o", Path.Combine(temp, "SePatch.esm"), "-p", "Spriggit.Yaml.Starfield", "-v", "0.41.0", "-d", order.Data],
            standIn.Started.Skip(1));
        Assert.Equal(["SeBase.esm", "SeLight.esm", "SeMedium.esm", "SePatch.esm"], opened.Plugins); // the masters as its header lists them
        Assert.Equal(3, opened.ChosenPlugin);
        Assert.Contains(folder, opened.Source);
        Assert.Equal("Se_LightRenamed", opened.Index.Find(order.Light)!.Value.EditorId);
        Assert.Equal(records, opened.Index.In(3).Select(r => r.Entry.FormKey));
        opened.Dispose();
        Assert.False(Directory.Exists(temp));
        Assert.Null(opened.LeftBehind);
    }

    [Fact]
    public void A_folder_that_is_not_empty_or_in_Data_and_a_master_elsewhere_are_refused_before_anything_runs()
    {
        using var order = new SessionTests.Order();
        using var standIn = new StandIn(order.Dir);
        using var session = order.Open();
        void Refused(string plugin, string folder, string why) =>
            Assert.Contains(why, Assert.Throws<SessionException>(() => { Export(session, plugin, folder); }).Message);

        Refused("SePatch.esm", order.Data, "in the folder used as the game's Data folder");
        Refused("SePatch.esm", Directory.CreateDirectory(Path.Combine(order.Data, "sub")).FullName, "in the folder used as the game's Data folder");
        Refused("SePatch.esm", Path.Combine(order.Dir, "none"), "doesn't exist");
        var used = Folder(order);
        var kept = Path.Combine(used, "mine.txt");
        File.WriteAllText(kept, "mine");
        Refused("SePatch.esm", used, "isn't empty");
        Assert.Equal("mine", File.ReadAllText(kept));

        using var apart = new SessionTests.Order(); // its masters are beside it, not in the Data folder
        using var elsewhere = ContentSession.Open(new() { DataDir = Folder(order, "NoGame"), Plugins = [apart.PluginFile("SePatch.esm")] });
        Assert.Contains("SeBase.esm isn't in", Spriggit.ExportProblem(elsewhere, elsewhere.ChosenPlugin!.Value, Folder(order, "empty")));
        // as with Mod Organizer, when an old copy of an open master is still in the Data folder
        using var two = ContentSession.Open(new() { DataDir = order.Data, Plugins = [apart.PluginFile("SePatch.esm")] });
        var other = Spriggit.ExportProblem(two, two.ChosenPlugin!.Value, Folder(order, "empty"));
        Assert.Contains($"it would take {order.PluginFile("SeBase.esm")}, but {apart.PluginFile("SeBase.esm")} is the one that is open", other);
        Assert.Empty(standIn.Started);
    }

    /// <summary>Steam's usual folder is a Windows path, so on Linux Spriggit would look for the masters in a folder that isn't there.</summary>
    [Fact]
    public void On_Linux_a_folder_is_not_opened_without_a_Data_folder()
    {
        if (OperatingSystem.IsWindows()) return;
        using var order = new SessionTests.Order();
        using var session = order.Open();
        var folder = Folder(order);
        using (new StandIn(order.Dir)) Export(session, "SePatch.esm", folder);
        using var other = new SessionTests.Order();
        using var standIn = new StandIn(other.Dir);
        var refused = Assert.Throws<SessionException>(() => Spriggit.Open(StandIn.Program, Spriggit.Read(folder, out _)!, folder, new())).Message;
        Assert.Contains("--data", refused);
        Assert.DoesNotContain("C:", refused);
        Assert.Empty(standIn.Started);
    }

    [Theory]
    [InlineData("fail", "Spriggit failed (exit code 3)")]
    [InlineData("nothing", "didn't write")]
    public void A_failure_says_what_was_printed_and_what_is_left(string how, string why)
    {
        using var order = new SessionTests.Order();
        using var standIn = new StandIn(order.Dir);
        using var session = order.Open();
        var good = Folder(order, "good");
        Export(session, "SePatch.esm", good);
        var before = StandIn.TempFolders();

        StandIn.How(how);
        var folder = Folder(order);
        var failed = Assert.Throws<SessionException>(() => { Export(session, "SePatch.esm", folder); });
        Assert.Contains(why, failed.Message);
        Assert.Contains("stand-in: serialize", failed.Details);
        // what the program wrote stays, because the user may have put files there too
        Assert.Equal(how == "fail" ? 2 : 0, Directory.GetFileSystemEntries(folder).Length);
        if (how == "fail") Assert.StartsWith($"What the program wrote is still in {folder}, ", OutputFolder.Left(folder));
        else Assert.Null(OutputFolder.Left(folder));
        failed = Assert.Throws<SessionException>(() => { Open(order, good); });
        Assert.Contains(why, failed.Message);
        Assert.Equal(how == "fail", failed.Message.EndsWith($" It needs every master of SePatch.esm in {order.Data}, and looks nowhere else."));
        if (how == "fail") Assert.Contains("made-up reason \\u001b[31m", failed.Details); // no control character reaches the window
        Assert.Equal(before, StandIn.TempFolders());
    }

    [Fact]
    public void A_temp_folder_that_cannot_be_deleted_is_named()
    {
        if (!OperatingSystem.IsWindows()) return; // Linux deletes open files too
        using var order = new SessionTests.Order();
        using var standIn = new StandIn(order.Dir);
        var good = Folder(order, "good");
        using (var session = order.Open()) Export(session, "SePatch.esm", good);
        StandIn.How("fail");
        var before = StandIn.TempFolders();
        var lines = new List<string>();
        FileStream? held = null;
        Assert.Throws<SessionException>(() => Spriggit.Open(StandIn.Program, Spriggit.Read(good, out _)!, good, new() { DataDir = order.Data }, null, line =>
        {
            lock (lines)
            {
                lines.Add(line);
                held ??= new(Path.Combine(StandIn.TempFolders().Except(before).Single(), "held"), FileMode.Create, FileAccess.Write, FileShare.None);
            }
        }));
        var temp = Path.GetDirectoryName(held!.Name)!;
        held.Dispose();
        Directory.Delete(temp, true);
        Assert.Equal($"The temp folder {temp} couldn't be deleted. You can delete it.", lines[^1]);
    }

    [Fact]
    public async Task Cancel_stops_the_program_and_what_it_started()
    {
        using var order = new SessionTests.Order();
        using var standIn = new StandIn(order.Dir);
        using var session = order.Open();
        var good = Folder(order, "good");
        Export(session, "SePatch.esm", good);
        var before = StandIn.TempFolders();
        StandIn.How("wait");
        var folder = Folder(order);

        async Task Stopped(Action<CancellationToken> work)
        {
            using var cancel = new CancellationTokenSource();
            var running = Task.Run(() => work(cancel.Token));
            var programs = await standIn.Waiting();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => running.WaitAsync(TimeSpan.FromSeconds(30)));
            foreach (var program in programs)
                using (program) Assert.True(program.WaitForExit(TimeSpan.FromSeconds(10)));
        }
        await Stopped(cancel => Export(session, "SePatch.esm", folder, cancel));
        Assert.NotNull(OutputFolder.Left(folder));
        await Stopped(cancel => Open(order, good, cancel));
        Assert.Equal(before, StandIn.TempFolders());
    }

    [Theory]
    [InlineData("""{"PackageName":"Spriggit.Json.Starfield","Version":"0.41.1-some.5","Release":"Starfield","ModKey":"A b.esm"}""", null)]
    [InlineData("""{"PackageName":"Evil.Package","Version":"0.41.0","Release":"Starfield","ModKey":"A.esm"}""", "names the package \"Evil.Package\"")]
    [InlineData("""{"PackageName":"Spriggit.Yaml.Skyrim","Version":"0.41.0","Release":"SkyrimSE","ModKey":"A.esm"}""", "wasn't made by Spriggit for Starfield")]
    [InlineData("""{"PackageName":"Spriggit.Yaml.Starfield","Version":"0.41.0 --add-source x","Release":"Starfield","ModKey":"A.esm"}""", "isn't one")]
    [InlineData("""{"PackageName":"Spriggit.Yaml.Starfield","Version":"0.*","Release":"Starfield","ModKey":"A.esm"}""", "isn't one")]
    [InlineData("""{"PackageName":"Spriggit.Yaml.Starfield","Version":"0.41.0","Release":"Starfield","ModKey":"..\\A.esm"}""", "isn't a plugin's file name")]
    [InlineData("""{"PackageName":"Spriggit.Yaml.Starfield","Version":"0.41.0","Release":"Starfield","ModKey":"C:A.esm"}""", "isn't a plugin's file name")]
    [InlineData("""{"PackageName":"Spriggit.Yaml.Starfield","Version":"0.41.0","Release":"Starfield","ModKey":"../A.esm"}""", "isn't a plugin's file name")]
    [InlineData("""{"PackageName":"Spriggit.Yaml.Starfield","Version":"0.41.0","Release":"Starfield","ModKey":"A.exe"}""", "isn't a plugin's file name")]
    [InlineData("[]", "can't be read")]
    [InlineData("{", "can't be read")]
    public void Only_a_folder_that_names_a_known_package_a_version_and_a_plugin_is_used(string meta, string? wrong)
    {
        using var box = new Sandbox();
        Assert.Null(Spriggit.Read(box.Dir, out var why));
        Assert.Contains("isn't a Spriggit folder", why);
        File.WriteAllText(Path.Combine(box.Dir, "spriggit-meta.json"), meta);
        var read = Spriggit.Read(box.Dir, out why);
        if (wrong == null) Assert.Equal(new SpriggitFolder("Spriggit.Json.Starfield", "0.41.1-some.5", "A b.esm"), read);
        else
        {
            Assert.Null(read);
            Assert.Contains(wrong, why);
        }
    }

    [Fact]
    public void The_known_faults_are_told_for_the_version_that_has_them()
    {
        var about = Spriggit.About(Spriggit.Yaml, "0.41.0");
        foreach (var fault in new[] { "keep the plugin file", "tint", "terminal menus", "ship's components", "object template", "needs a master the plugin doesn't list" })
            Assert.Contains(fault, about);
        Assert.DoesNotContain("Known faults", Spriggit.About(Spriggit.Yaml, "0.41.1"));
        Assert.Contains("github.com", Spriggit.About(Spriggit.Yaml, "0.35.1"));
    }

    [Fact]
    public void Only_a_full_path_of_a_program_is_run()
    {
        using var box = new Sandbox();
        Assert.Null(ProgramRunner.Problem(StandIn.Program));
        Assert.Contains("isn't the full path", ProgramRunner.Problem("dotnet"));
        Assert.Contains("doesn't exist", ProgramRunner.Problem(Path.Combine(box.Dir, "none.exe")));
        var script = Path.Combine(box.Dir, "run.cmd");
        File.WriteAllText(script, "echo hi");
        if (OperatingSystem.IsWindows()) Assert.Contains("isn't a program (.exe)", ProgramRunner.Problem(script));
        var text = Path.Combine(box.Dir, "text.exe");
        File.WriteAllText(text, "not a program");
        Assert.Contains("can't be started", Assert.Throws<SessionException>(() => ProgramRunner.Run(text, [])).Message);
    }

    [Fact]
    public void The_program_is_kept_in_the_settings_and_a_damaged_entry_falls_back()
    {
        using var box = new Sandbox();
        var store = new SettingsStore(new AppPaths(box.Dir, Path.DirectorySeparatorChar), Logger.Null);
        var settings = new AppSettings();
        Assert.Equal(new SpriggitSettings { Program = "", Json = false, Version = "0.41.0" }, settings.Spriggit);
        settings.Spriggit = new() { Program = StandIn.Program, Json = true, Version = "0.40.1" };
        store.SavePrograms(settings);
        Assert.Equal(settings.Spriggit, store.Load().Spriggit);

        File.WriteAllText(store.FilePath, """{"Spriggit":null}""");
        Assert.Equal(new SpriggitSettings(), store.Load().Spriggit);
        File.WriteAllText(store.FilePath, """{"Spriggit":{"Program":"x","Version":"1.0 -p Evil"}}""");
        Assert.Equal(new SpriggitSettings { Program = "x" }, store.Load().Spriggit);
    }
}
