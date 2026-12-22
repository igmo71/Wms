namespace Wms.Mobile;

public partial class PickingRoutePage
{
    private Border CreateRouteCard(PickingRouteRow row)
    {
        var information = new VerticalStackLayout { Spacing = 2 };
        PickingCardViews.AddTap(information, row, OnStepTapped);
        if (row.HasStep)
        {
            var address = PickingCardViews.Columns(5, GridLength.Auto, GridLength.Star, GridLength.Auto);
            PickingCardViews.AddCell(address, PickingCardViews.Icon(row.ZoneIcon, 20, row.ZoneName), 0);
            PickingCardViews.AddCell(address, new Label
            {
                Text = row.Address, FontSize = 23, FontAttributes = FontAttributes.Bold,
                VerticalTextAlignment = TextAlignment.Center
            }, 1);
            PickingCardViews.AddCell(address, new Label
            {
                Text = row.StepQuantity, FontSize = 13, FontAttributes = FontAttributes.Bold,
                VerticalTextAlignment = TextAlignment.Center, MaxLines = 1,
                LineBreakMode = LineBreakMode.NoWrap, Margin = new Thickness(3, 0, 0, 0)
            }, 2);
            information.Children.Add(address);
        }

        var quantities = new VerticalStackLayout { Spacing = 2 };
        quantities.Children.Add(RouteQuantity(row.PlanText));
        var reserved = RouteQuantity(row.ReservedText);
        if (row.HasExpiredStock)
        {
            var reservation = new HorizontalStackLayout { HorizontalOptions = LayoutOptions.End, Spacing = 3 };
            reservation.Children.Add(reserved);
            reservation.Children.Add(PickingCardViews.Icon("picking_expiry_warning.png", 16,
                PickingCardViews.ExpiredStockDescription));
            quantities.Children.Add(reservation);
        }
        else quantities.Children.Add(reserved);
        var fact = RouteQuantity(row.FactText);
        fact.FontFamily = "OpenSansSemibold";
        fact.TextColor = row.FactColor;
        SemanticProperties.SetDescription(fact, row.FactDescription);
        quantities.Children.Add(fact);

        var summary = PickingCardViews.Columns(6, GridLength.Star, GridLength.Auto);
        PickingCardViews.AddCell(summary, new Label
        {
            Text = row.Heading, FontAttributes = FontAttributes.Bold, LineBreakMode = LineBreakMode.WordWrap
        }, 0);
        PickingCardViews.AddCell(summary, quantities, 1);
        information.Children.Add(summary);
        if (row.HasDetail) information.Children.Add(new Label { Text = row.Detail, FontSize = 13 });
        if (row.StockSummary.HasFreeStock) information.Children.Add(RouteCaption(row.StockSummary.FreeStockText));
        if (row.StockSummary.HasShortage)
        {
            var shortage = RouteCaption(row.StockSummary.ShortageText);
            shortage.SetAppThemeColor(Label.TextColorProperty, Color.FromArgb("#A12622"), Color.FromArgb("#FFB4AB"));
            information.Children.Add(shortage);
        }

        var content = new VerticalStackLayout { Spacing = 5 };
        content.Children.Add(information);
        if (row.Replenishment.IsVisible)
        {
            var replenishment = new Button
            {
                WidthRequest = 36, HeightRequest = 36, MinimumWidthRequest = 36, MinimumHeightRequest = 36,
                Padding = 6, CornerRadius = 6, ImageSource = "material_move_to_inbox.png",
                BackgroundColor = row.Replenishment.BackgroundColor, CommandParameter = row,
                HorizontalOptions = LayoutOptions.Start
            };
            PickingCardViews.Describe(replenishment, row.Replenishment.Hint);
            replenishment.Clicked += OnReplenishmentClicked;
            if (row.Replenishment.HasNumber)
            {
                var indicator = new HorizontalStackLayout { Spacing = 4, HorizontalOptions = LayoutOptions.Start };
                indicator.Children.Add(replenishment);
                indicator.Children.Add(PickingCardViews.ReplenishmentNumberLabel(row.Replenishment));
                content.Children.Add(indicator);
            }
            else content.Children.Add(replenishment);
        }
        if (row.CanChooseCell)
        {
            var chooseCell = new Button
            {
                Text = "Выбрать ячейку", HorizontalOptions = LayoutOptions.Start, FontSize = 13,
                Padding = new Thickness(8, 4), CommandParameter = row
            };
            chooseCell.Clicked += OnChooseCellClicked;
            content.Children.Add(chooseCell);
        }

        var card = new Border { Padding = 10, Content = content };
        if (row.IsCurrent)
        {
            card.StrokeThickness = 3;
            card.SetAppThemeColor(Border.BackgroundColorProperty, Color.FromArgb("#F0F0F0"), Color.FromArgb("#353535"));
            card.SetAppTheme<Brush>(Border.StrokeProperty, new SolidColorBrush(Color.FromArgb("#707070")),
                new SolidColorBrush(Color.FromArgb("#A0A0A0")));
        }
        return card;
    }

    private static Label RouteQuantity(string text) => new()
    {
        Text = text, HorizontalTextAlignment = TextAlignment.End,
        MaxLines = 1, LineBreakMode = LineBreakMode.NoWrap
    };

    private static Label RouteCaption(string text) => new()
    {
        Text = text, FontSize = 12, HorizontalTextAlignment = TextAlignment.End
    };
}
