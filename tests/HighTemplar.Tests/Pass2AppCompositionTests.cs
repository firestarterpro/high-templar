using System.Reflection;
using HighTemplar.Application;
using HighTemplar.Application.Providers;
using HighTemplar.Engine;
using HighTemplar.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Http;
using Xunit;

namespace HighTemplar.Tests;

public class Pass2AppGlossaryFailSoftTests
{
    sealed class ThrowingGlossary : IGlossarySource
    {
        public int Reads;
        public Glossary Current { get { Reads++; throw new StateAccessException("Decrypt state", "glossary.dat", new InvalidOperationException()); } }
    }

    [Fact]
    public void An_unreadable_glossary_file_yields_an_empty_glossary_instead_of_throwing_and_is_retried_later()
    {
        using var dir = new TempDir();
        var path = dir.File("glossary.dat");
        File.WriteAllBytes(path, [1, 2, 3, 4, 5, 6, 7, 8]); // not a valid protected blob
        var store = new ProtectedGlossaryStore(new ProtectedFile(path, new XorProtector()));
        Assert.Same(Glossary.Empty, store.Current);

        // The damage was not remembered: once a good glossary is saved it is served.
        store.Save(new Glossary([new GlossaryEntry(GlossaryKind.Term, "Psionic Storm", ["psychic storm"])]));
        Assert.Single(store.Current.Entries);
    }

    [Fact]
    public async Task The_pipeline_degrades_to_no_glossary_when_the_glossary_source_throws()
    {
        var rig = new Rig(Rig.OneUtterance());
        var throwing = new ThrowingGlossary();
        var pipeline = new ModePipeline(rig.Transform, rig.Retry, throwing, rig.Meter, rig.Clock);
        var outcome = await pipeline.RunAsync(new ModeRequest("hello world", DictationMode.CopilotChat, new TargetInfo(), new DictationSettings(), Guid.NewGuid(), Guid.NewGuid()), default);
        Assert.Equal(TransformOutcome.Succeeded, outcome.Outcome);
        Assert.Equal("Hello world.", outcome.Text);
        Assert.Equal(1, throwing.Reads); // read once per request, not once per use
        Assert.Equal(1, rig.Transform.Calls);
    }

    [Theory]
    [InlineData(DictationMode.Raw)]
    [InlineData(DictationMode.CopilotChat)]
    [InlineData(DictationMode.Clean)]
    public async Task A_take_is_still_inserted_when_the_glossary_cannot_be_read(DictationMode mode)
    {
        var rig = new Rig(Rig.OneUtterance(r => r.Settings.Current = new DictationSettings { Mode = mode, AutoMode = false }));
        var coordinator = new DictationCoordinator(rig.Mic, rig.Stt, new ModePipeline(rig.Transform, rig.Retry, new ThrowingGlossary(), rig.Meter, rig.Clock),
            rig.Store, rig.Targets, rig.Insertion, rig.Settings, new DefaultModeResolver(), rig.Diagnostics, rig.Clock, rig.Retry, rig.Meter);
        var done = new TaskCompletionSource<SessionResult>();
        coordinator.SessionEnded += r => done.TrySetResult(r);
        Assert.True((await coordinator.StartAsync(RecordingStyle.Tap)).Ok);
        var session = await done.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var take = Assert.Single(session.Takes);
        Assert.Equal(TakeOutcome.Inserted, take.Outcome);
        Assert.NotEqual(ReasonCode.InternalError, session.EndReason);
        Assert.Single(rig.Insertion.Inserted);
    }
}

public class Pass2AppCompositionTests
{
    static ServiceProvider Build(Rig rig, string root, Action<IServiceCollection>? more = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAudioSource>(rig.Mic);
        services.AddSingleton<ITargetService>(rig.Targets);
        services.AddSingleton<IInsertionService>(rig.Insertion);
        services.AddHighTemplarPersistence(root, new XorProtector());
        services.AddHighTemplarApplication(Path.Combine(root, "Offline"));
        more?.Invoke(services);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
    }

    static T? FieldOfType<T>(object owner) where T : class =>
        owner.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
            .Where(f => typeof(T).IsAssignableFrom(f.FieldType)).Select(f => f.GetValue(owner)).OfType<T>().FirstOrDefault();

    [Fact]
    public async Task The_learning_book_is_built_from_the_persisted_settings_and_reaches_the_mode_resolver()
    {
        using var dir = new TempDir();
        using var sp = Build(new Rig(Rig.OneUtterance()), dir.Path);
        sp.GetRequiredService<ProtectedSettingsStore>().Update(p => p with
        {
            Learning = LearningLevel.Medium,
            Preferences =
            [
                new(Guid.NewGuid(), PreferenceKind.AppMode, "", "Coding", "notepad", 1, true),
                new(Guid.NewGuid(), PreferenceKind.Replacement, "teh", "the", "", 1, true)
            ]
        });

        var book = sp.GetRequiredService<PreferenceBook>();
        Assert.Equal(2, book.Items.Count);
        Assert.Equal(LearningLevel.Medium, book.Learning);
        var resolver = sp.GetRequiredService<IModeResolver>();
        Assert.Equal(ModeCatalog.Canonical(DictationMode.Coding), resolver.Resolve("hello there", "notepad", new DictationSettings { Mode = DictationMode.Clean, AutoMode = true }));
        Assert.Equal(DictationMode.Clean, resolver.Resolve("hello there", "word", new DictationSettings { Mode = DictationMode.Clean, AutoMode = true }));
        await Task.CompletedTask;
    }

    [Fact]
    public void The_optional_services_the_pipeline_and_coordinator_take_are_not_null_in_the_production_container()
    {
        using var dir = new TempDir();
        using var sp = Build(new Rig(Rig.OneUtterance()), dir.Path);
        var pipeline = sp.GetRequiredService<ModePipeline>();
        var coordinator = sp.GetRequiredService<DictationCoordinator>();
        Assert.NotNull(FieldOfType<PreferenceBook>(pipeline));
        Assert.Same(sp.GetRequiredService<PreferenceBook>(), FieldOfType<PreferenceBook>(pipeline));
        Assert.NotNull(FieldOfType<IOfflineTranscriber>(coordinator));
        Assert.Same(sp.GetRequiredService<IInsertionTransactionLog>(), coordinator.TransactionLog);
        Assert.Same(sp.GetRequiredService<IUsageMeter>(), FieldOfType<IUsageMeter>(coordinator));
        Assert.NotNull(FieldOfType<IUsageMeter>(coordinator));
    }

    [Fact]
    public void The_container_serves_the_protected_glossary_store_and_not_the_empty_default()
    {
        using var dir = new TempDir();
        using var sp = Build(new Rig(Rig.OneUtterance()), dir.Path);
        Assert.IsType<ProtectedGlossaryStore>(sp.GetRequiredService<IGlossarySource>());
    }

    sealed class CapturingFilter(Dictionary<string, HttpMessageHandler> seen) : IHttpMessageHandlerBuilderFilter
    {
        public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
        {
            next(builder);
            if (builder.Name is { } name) seen[name] = builder.PrimaryHandler;
        };
    }

    [Fact]
    public void The_long_lived_provider_clients_use_a_primary_handler_that_recycles_pooled_connections()
    {
        using var dir = new TempDir();
        var seen = new Dictionary<string, HttpMessageHandler>();
        using var sp = Build(new Rig(Rig.OneUtterance()), dir.Path, s => s.AddSingleton<IHttpMessageHandlerBuilderFilter>(new CapturingFilter(seen)));
        _ = sp.GetRequiredService<GroqTranscriptionProvider>();
        _ = sp.GetRequiredService<GroqTransformProvider>();
        Assert.Equal(2, seen.Count);
        Assert.All(seen.Values, handler =>
        {
            var sockets = Assert.IsType<SocketsHttpHandler>(handler);
            Assert.InRange(sockets.PooledConnectionLifetime, TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(5));
        });
    }
}
