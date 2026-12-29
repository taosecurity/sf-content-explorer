using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using ContentExplorer.Core;
using Mutagen.Bethesda.Plugins;
using SfModCheck;

namespace ContentExplorer.App;

// The links both ways: the "Names files" tab lists the files of the record in view, and the File tab the records that
// name the picked file. A line of either opens the other side.
internal sealed partial class MainWindow
{
    private CancellationTokenSource? _filesReading;
    private (ModContents Mod, FormKey Key)? _filesShown;

    /// <summary>The newest read of a record's files; it ends when the tab shows them.</summary>
    internal Task FilesReading { get; private set; } = Task.CompletedTask;

    private void SetUpLinks()
    {
        // not on selection: the arrows move through the lists without leaving what is in view
        OnOpen<NamedFileLine>(NamedFiles, OpenNamed);
        OnOpen<NamingRecordLine>(NamingRecords, OpenNaming);
        RightTabs.SelectionChanged += (_, e) =>
        {
            if (e.Source == RightTabs) ShowNamedFiles();
        };
        ShowNamedFiles();
    }

    private void OpenNamed(NamedFileLine line)
    {
        NamedWhy.IsVisible = !line.Opens;
        if (line.File is not { } file)
        {
            NamedWhy.Text = $"This line has no file to open in {(OpenMod is { Source: ModSource.Game } ? "the game's files" : "the opened mod")}: {line.Where}";
            return;
        }
        _file = file;
        ShowFile();
        RightTabs.SelectedItem = FileTab;
    }

    private void OpenNaming(NamingRecordLine line)
    {
        Go(line.Record); // does nothing when the record is already the one in view
        RightTabs.SelectedItem = RecordTab;
    }

    /// <summary>Drops what was read: another record, mod or load order.</summary>
    private void ForgetNamedFiles()
    {
        _filesReading?.Cancel(); // its own run disposes it
        _filesReading = null;
        _filesShown = null;
        NamedFiles.ItemsSource = null;
        NamedWhy.IsVisible = false;
    }

    /// <summary>Lists the files the record in view names. Nothing is read while another tab is in front.</summary>
    private void ShowNamedFiles()
    {
        if (RightTabs.SelectedItem != LinksTab) return;
        FormKey? key = _at < 0 ? null : _history[_at];
        if (OpenMod is not { } mod || mod.Session != OpenSession || key is not { } record)
        {
            ForgetNamedFiles();
            NamedStatus.Text = OpenMod == null ? "Open a mod or the game's files from the File menu to see which files a record names."
                : "Pick a record to see which files it names.";
            return;
        }
        if (_filesShown == (mod, record)) return;
        ForgetNamedFiles();
        _filesShown = (mod, record);
        NamedStatus.Text = _triaging?.Mod == mod ? "Waiting for triage to end..." : "Looking for the files...";
        var cancel = _filesReading = new CancellationTokenSource();
        FilesReading = ReadNamedFilesAsync(mod, record, cancel);
    }

    private async Task ReadNamedFilesAsync(ModContents mod, FormKey record, CancellationTokenSource cancel)
    {
        var token = cancel.Token;
        try
        {
            if (_triaging?.Mod == mod)
            {
                await Triaging.WaitAsync(token); // FilesOf would hold a thread until triage ends
                if (_filesReading == cancel) NamedStatus.Text = "Looking for the files...";
            }
            var files = await Task.Run(() => mod.FilesOf(record, cancel: token), token);
            if (_filesReading != cancel) return;
            NamedStatus.Text = files?.From ?? "The open load order has no such record.";
            NamedFiles.ItemsSource = files?.Lines;
        }
        catch (OperationCanceledException) { } // another record, or the mod was closed
        catch (Exception e)
        {
            _session.Log.Error("Listing a record's files failed", e);
            if (_filesReading == cancel)
            {
                NamedStatus.Text = Failed("Listing the files", e);
                _filesShown = null; // the tab's next showing tries again
            }
        }
        finally
        {
            if (_filesReading == cancel) _filesReading = null;
            cancel.Dispose();
        }
    }
}
