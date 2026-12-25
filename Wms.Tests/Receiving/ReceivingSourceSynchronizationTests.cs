using Microsoft.EntityFrameworkCore;
using Wms.Application.Receiving;
using Wms.Common;
using Wms.Data;
using Wms.Domain;
using Wms.Integration.OneS;
using Wms.Tests.Infrastructure;

namespace Wms.Tests.Receiving;

[Collection(SqlDatabaseCollection.Name)]
public sealed class ReceivingSourceSynchronizationTests(SqlDatabase database)
{
    [Fact]
    public async Task Failed_read_keeps_last_success_and_repeat_reprojects_without_new_version()
    {
        var refKey = Guid.NewGuid();
        var knownSku = Guid.NewGuid();
        var laterSku = Guid.NewGuid();
        var response = $$"""
            {"value":[{"Ref_Key":"{{refKey}}","Товары":[
              {"LineNumber":"1","Номенклатура_Key":"{{knownSku}}","Количество":2},
              {"LineNumber":"2","Номенклатура_Key":"{{knownSku}}","Количество":"3"},
              {"LineNumber":"3","Номенклатура_Key":"{{laterSku}}","Количество":4},
              {"LineNumber":"4","Номенклатура_Key":"{{knownSku}}","Количество":"unsupported"}
            ]}]}
            """;
        await using (var seed = database.CreateDbContext())
        {
            seed.StockKeepingUnits.Add(new StockKeepingUnit { Id = knownSku, Name = "Known" });
            await seed.SaveChangesAsync();
        }

        var reader = new StubReader(refKey, response);
        var useCase = new SynchronizeReceivingSource(
            reader, new ReceivingSourceParser(),
            new ReceivingSourceStore(database, new ReceivingSourceParser()), TimeProvider.System);
        Assert.True((await useCase.ExecuteAsync(refKey)).IsSuccess);

        await using (var first = database.CreateDbContext())
        {
            var source = await first.ReceivingSourceDocuments.SingleAsync(x => x.RefKey == refKey);
            var version = await first.ReceivingSourceVersions.Include(x => x.Lines)
                .SingleAsync(x => x.Id == source.LastSuccessfulVersionId);
            Assert.Equal(response, version.SnapshotJson);
            Assert.Equal(4, version.Lines.Count);
            Assert.Equal(3, version.Lines.Count(x => x.StockKeepingUnitId == knownSku));
            Assert.Null(version.CalculatePlan().QuantityFor(knownSku));
            Assert.True(version.CalculatePlan().HasUnknownSku);
            first.StockKeepingUnits.Add(new StockKeepingUnit { Id = laterSku, Name = "Later" });
            await first.SaveChangesAsync();
        }

        Assert.True((await useCase.ExecuteAsync(refKey)).IsSuccess);
        reader.Response = response.Replace("\"Количество\":2", "\"Количество\":6");
        Assert.True((await useCase.ExecuteAsync(refKey)).IsSuccess);
        reader.Response = "{";
        Assert.False((await useCase.ExecuteAsync(refKey)).IsSuccess);
        reader.Fail = true;
        Assert.False((await useCase.ExecuteAsync(refKey)).IsSuccess);

        await using var verify = database.CreateDbContext();
        var saved = await verify.ReceivingSourceDocuments.SingleAsync(x => x.RefKey == refKey);
        var current = await verify.ReceivingSourceVersions.Include(x => x.Lines)
            .SingleAsync(x => x.Id == saved.LastSuccessfulVersionId);
        Assert.Equal(2, await verify.ReceivingSourceVersions.CountAsync(x => x.ReceivingSourceDocumentId == saved.Id));
        Assert.Contains("\"Количество\":6", current.SnapshotJson);
        Assert.Equal(4, current.Lines.Count);
        Assert.Equal(4m, current.CalculatePlan().QuantityFor(laterSku));
        Assert.False(current.CalculatePlan().HasUnknownSku);
        Assert.Null(current.CalculatePlan().QuantityFor(knownSku));
        Assert.NotNull(saved.LastSuccessfulCheckAtUtc);
        Assert.NotNull(saved.LastAttemptAtUtc);
        Assert.Equal("1С недоступна", saved.LastAttemptError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Slow_read_owns_document_until_success_or_failure_is_saved(bool fails)
    {
        var key = Guid.NewGuid();
        var other = Guid.NewGuid();
        static string Body(Guid id, int number) =>
            $$"""{"value":[{"Ref_Key":"{{id}}","Number":"{{number}}","Товары":[]}]}""";
        var parser = new ReceivingSourceParser();
        SynchronizeReceivingSource Sync(IReceivingSourceReader reader) =>
            new(reader, parser, new ReceivingSourceStore(database, parser), TimeProvider.System);

        var slow = new DelayedReader();
        var pending = Sync(slow).ExecuteAsync(key);
        await slow.Entered.Task.WaitAsync(TimeSpan.FromSeconds(15));
        var fresh = Sync(new StubReader(key, Body(key, 2)));
        try
        {
            var busy = await fresh.ExecuteAsync(key);
            Assert.Equal(OperationErrorType.Conflict, busy.Error?.Type);
            await using var check = database.CreateDbContext();
            Assert.False(await check.ReceivingSourceDocuments.AnyAsync(x => x.RefKey == key));
            Assert.True((await Sync(new StubReader(other, Body(other, 1))).ExecuteAsync(other)).IsSuccess);
        }
        finally
        {
            slow.Response.TrySetResult(fails
                ? OperationError.Failure("Сбой чтения")
                : new ReceivingSourceRead(key, Body(key, 1)));
        }
        Assert.Equal(!fails, (await pending).IsSuccess);
        Assert.True((await fresh.ExecuteAsync(key)).IsSuccess);
        await using var db = database.CreateDbContext();
        var document = await db.ReceivingSourceDocuments.SingleAsync(x => x.RefKey == key);
        Assert.Null(document.LastAttemptError);
        var latest = await db.ReceivingSourceVersions.SingleAsync(x => x.Id == document.LastSuccessfulVersionId);
        Assert.Equal(Body(key, 2), latest.SnapshotJson);
    }

    private sealed class DelayedReader : IReceivingSourceReader
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<OperationResult<ReceivingSourceRead>> Response { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<OperationResult<ReceivingSourceRead>> ReadAsync(Guid refKey, CancellationToken ct)
        {
            Entered.TrySetResult();
            return Response.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
        }
    }

    private sealed class StubReader(Guid refKey, string response) : IReceivingSourceReader
    {
        public bool Fail { get; set; }
        public string Response { get; set; } = response;

        public Task<OperationResult<ReceivingSourceRead>> ReadAsync(Guid requested, CancellationToken ct) =>
            Task.FromResult<OperationResult<ReceivingSourceRead>>(Fail
                ? OperationError.Failure("1С недоступна")
                : new ReceivingSourceRead(refKey, Response));
    }
}
