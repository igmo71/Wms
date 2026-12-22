namespace Wms.Mobile;

public partial class PickingSkuPage
{
    private static readonly Color SkuTextColor = Color.FromArgb("#202124");

    private Border CreateSkuCard(PickingSkuPlanRow row)
    {
        var quantities = new VerticalStackLayout { Spacing = 2 };
        quantities.Children.Add(new Label
        {
            Text = row.PlanText, TextColor = SkuTextColor, HorizontalTextAlignment = TextAlignment.End
        });
        var reserve = new HorizontalStackLayout { HorizontalOptions = LayoutOptions.End, Spacing = 3 };
        reserve.Children.Add(new Label { Text = "Резерв", TextColor = SkuTextColor });
        if (row.HasStock) reserve.Children.Add(PickingCardViews.Icon("picking_shelf.png", 18, "Комплектация"));
        reserve.Children.Add(new Label { Text = row.StorageText, TextColor = SkuTextColor });
        if (row.HasExpiredStorageStock) reserve.Children.Add(PickingCardViews.Icon(
            "picking_expiry_warning.png", 16, PickingCardViews.ExpiredStockDescription));
        if (row.HasReserveStock)
        {
            reserve.Children.Add(new Label { Text = "+", TextColor = SkuTextColor });
            reserve.Children.Add(PickingCardViews.Icon("picking_pallet.png", 18, "Хранение"));
            reserve.Children.Add(new Label { Text = row.ReserveText, TextColor = SkuTextColor });
            if (row.HasExpiredReserveStock) reserve.Children.Add(PickingCardViews.Icon(
                "picking_expiry_warning.png", 16, PickingCardViews.ExpiredStockDescription));
        }
        quantities.Children.Add(reserve);
        var fact = new Label
        {
            Text = row.FactText, TextColor = row.FactColor, FontFamily = "OpenSansSemibold",
            HorizontalTextAlignment = TextAlignment.End
        };
        SemanticProperties.SetDescription(fact, row.FactDescription);
        quantities.Children.Add(fact);

        var header = PickingCardViews.Columns(6, GridLength.Star, GridLength.Auto);
        PickingCardViews.AddTap(header, row.SkuId, OnSkuTapped);
        PickingCardViews.AddCell(header, new Label
        {
            Text = row.Name, FontAttributes = FontAttributes.Bold, TextColor = SkuTextColor,
            LineBreakMode = LineBreakMode.WordWrap
        }, 0);
        PickingCardViews.AddCell(header, quantities, 1);

        var content = new VerticalStackLayout { Spacing = 5 };
        content.Children.Add(header);
        if (row.StockSummary.HasFreeStock) content.Children.Add(SkuCaption(row.StockSummary.FreeStockText, SkuTextColor));
        if (row.StockSummary.HasShortage) content.Children.Add(SkuCaption(row.StockSummary.ShortageText, Color.FromArgb("#A12622")));
        if (row.HasReceivingStock) content.Children.Add(SkuCaption(row.ReceivingStockText, Color.FromArgb("#505050")));

        View? actions = row.CanViewStock
            ? CreateSkuAction("material_info.png", row.SkuId, "Остатки SKU по ячейкам", OnSkuInfoClicked)
            : null;
        if (row.Replenishment.IsVisible)
        {
            var replenishment = CreateSkuAction("material_move_to_inbox.png", row.SkuId,
                row.Replenishment.Hint, OnReplenishmentClicked);
            replenishment.BackgroundColor = row.Replenishment.BackgroundColor;
            var actionRow = new HorizontalStackLayout { Spacing = 4, VerticalOptions = LayoutOptions.Start };
            if (actions is not null) actionRow.Children.Add(actions);
            actionRow.Children.Add(replenishment);
            if (row.Replenishment.HasNumber)
            {
                var number = PickingCardViews.ReplenishmentNumberLabel(row.Replenishment);
                number.TextColor = SkuTextColor;
                actionRow.Children.Add(number);
            }
            actions = actionRow;
        }

        if (row.Entries.Count > 0)
        {
            var entries = new VerticalStackLayout { Spacing = 4 };
            foreach (var entry in row.Entries) entries.Children.Add(CreateSkuEntry(entry));
            if (actions is null) content.Children.Add(entries);
            else
            {
                var footer = PickingCardViews.Columns(6, GridLength.Auto, GridLength.Star);
                PickingCardViews.AddCell(footer, actions, 0);
                PickingCardViews.AddCell(footer, entries, 1);
                content.Children.Add(footer);
            }
        }
        else if (actions is not null) content.Children.Add(actions);

        return new Border { BackgroundColor = row.BackgroundColor, Content = content };
    }

    private Grid CreateSkuEntry(PickingEntryListRow entry)
    {
        var grid = PickingCardViews.Columns(5, GridLength.Star, GridLength.Auto);
        if (entry.CanReturn) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        PickingCardViews.AddCell(grid, new Label
        {
            Text = entry.Address, FontSize = 16, TextColor = SkuTextColor,
            VerticalTextAlignment = TextAlignment.Center, LineBreakMode = LineBreakMode.WordWrap
        }, 0);
        PickingCardViews.AddCell(grid, new Label
        {
            Text = entry.QuantityText, FontSize = 16, TextColor = SkuTextColor,
            FontFamily = "OpenSansSemibold", VerticalTextAlignment = TextAlignment.Center
        }, 1);
        if (entry.CanReturn)
        {
            var button = CreateSkuAction("material_undo.png", entry.Id, "Вернуть в исходную ячейку", OnReturnClicked);
            SemanticProperties.SetDescription(button, entry.ReturnDescription);
            PickingCardViews.AddCell(grid, button, 2);
        }
        if (entry.HasExpiration)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            PickingCardViews.AddCell(grid, new Label
            {
                Text = entry.ExpirationText, FontSize = 12, TextColor = Color.FromArgb("#505050")
            }, 0, 1, grid.ColumnDefinitions.Count);
        }
        return grid;
    }

    private Button CreateSkuAction(string image, Guid parameter, string description, EventHandler clicked)
    {
        var button = new Button
        {
            Style = (Style)Resources["SkuCardAction"], ImageSource = image, CommandParameter = parameter,
            HorizontalOptions = LayoutOptions.Start, VerticalOptions = LayoutOptions.Start
        };
        PickingCardViews.Describe(button, description);
        button.Clicked += clicked;
        return button;
    }

    private static Label SkuCaption(string text, Color color) => new()
    {
        Text = text, TextColor = color, FontSize = 12, HorizontalTextAlignment = TextAlignment.End
    };
}
