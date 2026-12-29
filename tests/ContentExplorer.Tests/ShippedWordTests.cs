// Nothing this repo ships names one other plugin editor. Only the credit its license asks for stays:
// the NOTICE of the copied sf-mod-check, and one line at the head of each of the two tables made from that editor's
// files. The search words are built from pieces, so this file doesn't match itself.
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace ContentExplorer.Tests;

public class ShippedWordTests
{
    static readonly Regex Word = new(string.Join('|', new[] { "x", "sf1", "tes4", "tes5", "fo3", "fnv", "fo4", "fo76", "sse" }.Select(start => start + "edit")),
        RegexOptions.IgnoreCase);

    const string Notice = "vendor/sf-mod-check/NOTICE";
    static readonly string[] Tables = ["vendor/sf-mod-check/data/engine-forms.txt", "vendor/sf-mod-check/data/field-priorities.txt"];

    /// <summary>Folders that are built or are git's own, so nothing in them is part of the repo.</summary>
    static readonly string[] NotShipped = [".git", ".vs", "bin", "obj", "dist", "TestResults", "__pycache__"];

    static IEnumerable<string> Files(string folder) =>
        Directory.GetFiles(folder).Concat(Directory.GetDirectories(folder)
            .Where(d => !NotShipped.Contains(Path.GetFileName(d), StringComparer.OrdinalIgnoreCase))
            .SelectMany(Files));

    /// <summary>The files inside a zip or a NuGet package, which are compressed there.</summary>
    static IEnumerable<(string Name, byte[] Bytes)> Packed(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        foreach (var entry in zip.Entries)
        {
            using var body = new MemoryStream();
            using (var from = entry.Open()) from.CopyTo(body);
            yield return (entry.FullName, body.ToArray());
        }
    }

    // Latin1 reads every byte; dropping the zero bytes also finds the word in UTF-16.
    static string[] Lines(byte[] bytes) => Encoding.Latin1.GetString(bytes).Replace("\0", "").Split('\n');

    [Fact]
    public void Shipped_files_do_not_name_the_other_editor()
    {
        var files = Files(Repo.Root).Select(f => Path.GetRelativePath(Repo.Root, f).Replace('\\', '/')).ToList();
        // A copy of the source that leaves files out would pass without reading them.
        foreach (var expected in new[] { "README.md", "NOTICE", "tools/make_beta_zip.py", "src/ContentExplorer.Core/ProgramRunner.cs", Notice }.Concat(Tables))
            Assert.Contains(expected, files);

        var found = new List<string>();
        var credits = Tables.ToDictionary(t => t, _ => 0);
        foreach (var file in files)
        {
            if (Word.IsMatch(file)) found.Add($"{file}: its name");
            if (file == Notice) continue;
            var path = Path.Combine(Repo.Root, file);
            if (file.EndsWith(".nupkg", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                foreach (var (name, bytes) in Packed(path))
                    if (Word.IsMatch(name) || Lines(bytes).Any(l => Word.IsMatch(l))) found.Add($"{file} > {name}");
            var lines = Lines(File.ReadAllBytes(path));
            for (int i = 0; i < lines.Length; i++)
            {
                if (!Word.IsMatch(lines[i])) continue;
                var line = lines[i].TrimEnd('\r');
                if (credits.ContainsKey(file) && line.StartsWith("# ") && line.EndsWith("MPL-2.0; see NOTICE.") && ++credits[file] == 1) continue;
                found.Add($"{file}:{i + 1}: {line.Trim()}");
            }
        }
        Assert.True(found.Count == 0, $"{found.Count} line(s) of the shipped files name it:\n" + string.Join("\n", found.Take(40)));
    }

    /// <summary>The credit gives what the license asks for, once: the project, its address, its authors, and the license.</summary>
    [Fact]
    public void The_notice_holds_the_license_credit_and_no_more()
    {
        var lines = File.ReadAllLines(Path.Combine(Repo.Root, Notice));
        var credit = Assert.Single(lines, l => Word.IsMatch(l));
        Assert.Contains("https://github.com/TES5" + "Edit/", credit);
        Assert.Contains("by ElminsterAU and the x" + "Edit team, under the Mozilla Public", credit);
    }

    /// <summary>The BuildKit that sf-mod-check 0.41.0 itself pins (0.10.2) names it in its messages, and the program holds
    /// that library.</summary>
    [Fact]
    public void The_build_library_does_not_name_the_other_editor() =>
        Assert.DoesNotContain(Lines(File.ReadAllBytes(typeof(BuildKit.Plugin).Assembly.Location)), l => Word.IsMatch(l));
}
