using HighTemplar.Engine;
using HighTemplar.Persistence;

namespace HighTemplar.Tests;

public class StorageIndexIntegrationTests
{
    const string Registry = """
        # High Templar

        id: proj-high-templar
        name: High Templar: Psionic Speech
        aliases: high-templar, Windows dictation
        subname: Windows Dictation Utility
        kind: project
        purpose: Windows hotkey dictation and text transformation utility.
        local_path: C:\Synthetic\Path
        github_repo: firestarterpro/high-templar
        critical_restrictions:
        - Rules file imports the stack rules.

        ## Summary
        name: ignored because it is below the front matter
        """;

    [Fact]
    public void Registry_front_matter_becomes_a_project_record_without_local_paths()
    {
        var p = RegistryImporter.ParseProject(Registry)!;
        Assert.Equal("proj-high-templar", p.Id);
        Assert.Equal("High Templar: Psionic Speech", p.Name);
        Assert.Contains("high-templar", p.Aliases);
        Assert.Contains("Windows dictation", p.Aliases);
        Assert.Contains("high templar psionic speech", p.Aliases);
        Assert.Equal(["firestarterpro/high-templar"], p.Repos);
        Assert.Contains("dictation", p.Summary);
        Assert.DoesNotContain("Synthetic", p.ToString());
    }

    [Fact]
    public void Non_project_and_nameless_files_are_skipped_and_counted()
    {
        var (snap, skipped) = RegistryImporter.BuildSnapshot([Registry, "name: Some Mod\nkind: mod\n", "no front matter here", Registry], new FakeClock().UtcNow);
        Assert.Single(snap.Projects);
        Assert.Equal(2, skipped);
    }

    [Fact]
    public void Imported_registry_drives_recognition_and_vocabulary()
    {
        var (snap, _) = RegistryImporter.BuildSnapshot([Registry], new FakeClock().UtcNow);
        var cat = new StaticProjectCatalog(snap);
        var m = new ProjectRecognizer(cat).Recognize("add a test to the windows dictation project", "", new FakeClock().UtcNow);
        Assert.Equal("proj-high-templar", m.Project!.Id);
        Assert.Contains(new CatalogVocabularyProvider(cat).Terms(), t => t.Canonical == "high-templar");
    }

    [Fact]
    public void Protected_catalog_store_round_trips_ignores_bad_json_and_is_not_plaintext()
    {
        using var dir = new TempDir();
        string path = dir.File("projects.dat");
        var store = new ProtectedProjectCatalogStore(new ProtectedFile(path, new XorProtector()));
        Assert.Empty(store.Current.Projects);
        var (imported, skipped) = store.ImportRegistry([Registry], new FakeClock().UtcNow);
        Assert.Equal((1, 0), (imported, skipped));
        Assert.DoesNotContain("Psionic", File.ReadAllText(path));

        var again = new ProtectedProjectCatalogStore(new ProtectedFile(path, new XorProtector()));
        Assert.Single(again.Current.Projects);
        Assert.Equal(ReasonCode.InvalidSettings, again.ImportJson("{broken"));
        Assert.Single(again.Current.Projects);
        Assert.Equal(ReasonCode.None, again.ImportJson(Snapshot2().ToJson()));
        Assert.Equal("p9", again.Current.Projects[0].Id);
    }

    static ProjectCatalogSnapshot Snapshot2() => new(1, default, [new("p9", "Nine", [], [], [], [])]);

    [Fact]
    public void A_corrupt_protected_file_yields_an_empty_catalog_not_an_exception()
    {
        using var dir = new TempDir();
        string path = dir.File("projects.dat");
        File.WriteAllBytes(path, [1, 2, 3, 4]);
        var store = new ProtectedProjectCatalogStore(new ProtectedFile(path, new XorProtector()));
        Assert.Empty(store.Current.Projects);
    }
}

public class VocabularyMergeTests
{
    [Fact]
    public void Settings_hints_come_first_and_the_cap_applies()
    {
        var cat = new StaticProjectCatalog(new(1, default, [new("a", "Alpha", [], ["o/beta"], [], [])]));
        var merged = VocabularyHintMerger.Merge(["Zed", "alpha"], new CatalogVocabularyProvider(cat));
        Assert.Equal(["Zed", "alpha", "beta"], merged);
        Assert.Single(VocabularyHintMerger.Merge(["Zed"], new CatalogVocabularyProvider(cat), max: 1));
    }
}
