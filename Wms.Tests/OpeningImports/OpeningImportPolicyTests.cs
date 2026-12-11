using Wms.Application.OpeningImports;
using Wms.Domain.Enums;

namespace Wms.Tests.OpeningImports;

public sealed class OpeningImportPolicyTests
{
    [Fact]
    public void Exclusions_keep_approved_loss_visible_and_block_new_stock_in_empty_exception()
    {
        var zeroAddress = new OpeningExportRow
        {
            RowNumber = 3278,
            Area = "(1) Фронтальные стеллажи",
            CellGroup = "Помещение 1",
            Address = "0A00A1",
            CellKind = "Хранение",
            SourceQuantity = "-220",
            Quantity = -220m
        };
        var zeroDecision = OpeningImportPolicy.Interpret(zeroAddress);
        Assert.Equal(OpeningImportRowOutcome.Excluded, zeroDecision.Outcome);
        Assert.Equal<decimal?>(-220m, zeroDecision.Source.Quantity);

        var emptyMismatchedRoom = new OpeningExportRow
        {
            RowNumber = 11451,
            Area = "(3) Мезонин 1 этаж 2",
            CellGroup = "Помещение 3",
            Address = "4A10A1",
            CellKind = "Хранение"
        };
        Assert.Equal(OpeningImportRowOutcome.Excluded,
            OpeningImportPolicy.Interpret(emptyMismatchedRoom).Outcome);
        Assert.Equal(OpeningImportRowOutcome.Blocking,
            OpeningImportPolicy.Interpret(emptyMismatchedRoom with
            {
                SourceQuantity = "1",
                Quantity = 1m
            }).Outcome);
    }

    [Theory]
    [InlineData("8F88A1")]
    [InlineData("9Z99A1")]
    [InlineData("9Z99A2")]
    [InlineData("9Z99A3")]
    public void Known_shipping_addresses_are_excluded_even_with_a_picking_label(string address)
    {
        var row = new OpeningExportRow
        {
            RowNumber = 3301,
            Area = "(1) Фронтальные стеллажи",
            CellGroup = "Помещение 1",
            Address = address,
            CellKind = "Комплектация",
            RequiresExpirationDate = false
        };

        var decision = OpeningImportPolicy.Interpret(row);
        Assert.Equal(OpeningImportRowOutcome.Excluded, decision.Outcome);
        Assert.Equal(address, decision.Address);
        Assert.Equal<ZoneType?>(ZoneType.Shipping, decision.Purpose);

        var withStock = OpeningImportPolicy.Interpret(row with
        {
            SkuId = Guid.NewGuid(), UnitOfMeasure = "упак",
            SourceQuantity = "-2", Quantity = -2m
        });
        Assert.Equal(OpeningImportRowOutcome.Excluded, withStock.Outcome);
        Assert.Equal<decimal?>(-2m, withStock.Source.Quantity);
    }
}
