namespace Wms.Mobile;

internal static class PickingCardViews
{
    public const string ExpiredStockDescription = "Есть товар с истёкшим сроком годности";

    public static View? BuildList<T>(IReadOnlyList<T> rows, Func<T, View> createCard)
    {
        if (rows.Count == 0) return null;
        var list = new VerticalStackLayout { Spacing = 5 };
        foreach (var row in rows) list.Children.Add(createCard(row));
        return list;
    }

    public static Grid Columns(double spacing, params GridLength[] widths)
    {
        var grid = new Grid { ColumnSpacing = spacing };
        foreach (var width in widths) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = width });
        return grid;
    }

    public static void AddCell(Grid grid, View view, int column, int row = 0, int columnSpan = 1)
    {
        if (column > 0) Grid.SetColumn((BindableObject)view, column);
        if (row > 0) Grid.SetRow((BindableObject)view, row);
        if (columnSpan > 1) Grid.SetColumnSpan((BindableObject)view, columnSpan);
        grid.Children.Add(view);
    }

    public static Image Icon(string source, double size, string description)
    {
        var image = new Image
        {
            Source = source, WidthRequest = size, HeightRequest = size,
            VerticalOptions = LayoutOptions.Center
        };
        Describe(image, description);
        return image;
    }

    public static void Describe(View view, string description)
    {
        ToolTipProperties.SetText(view, description);
        SemanticProperties.SetDescription(view, description);
    }

    public static void AddTap(View view, object parameter, EventHandler<TappedEventArgs> tapped)
    {
        var gesture = new TapGestureRecognizer { CommandParameter = parameter };
        gesture.Tapped += tapped;
        view.GestureRecognizers.Add(gesture);
    }

    public static View MarkUnavailable(Button button, bool unavailable)
    {
        if (!unavailable) return button;
        var overlay = new Grid { HorizontalOptions = LayoutOptions.Start };
        overlay.Children.Add(button);
        overlay.Children.Add(new Label
        {
            Text = "╱", FontSize = 24, TextColor = Color.FromArgb("#111111"),
            HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center,
            InputTransparent = true
        });
        return overlay;
    }
}
