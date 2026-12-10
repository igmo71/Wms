using Microsoft.Maui.ApplicationModel;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;
using Wms.Contracts.Mobile.V1;

namespace Wms.Mobile;

internal enum DocumentStatusTone { Neutral, Waiting, InProgress, Success, Failure }

internal readonly record struct DocumentStatusSymbol(
    string Glyph, string Description, DocumentStatusTone Tone)
{
    public Color TextColor => DocumentStatusSymbols.ColorFor(Tone);
    public FontAttributes GlyphFontAttributes => DocumentStatusSymbols.FontForGlyph(Glyph);

    public FormattedString FormatHeading(string number)
    {
        var heading = Format();
        heading.Spans.Insert(0, new Span { Text = number + " " });
        return heading;
    }

    public FormattedString Format(string? text = null)
    {
        var formatted = new FormattedString();
        if (Glyph.Length != 0)
            formatted.Spans.Add(new Span
            {
                Text = Glyph + " ",
                TextColor = TextColor,
                FontAttributes = GlyphFontAttributes
            });
        formatted.Spans.Add(new Span { Text = text ?? Description });
        return formatted;
    }
}

internal static class DocumentStatusSymbols
{
    public static DocumentStatusSymbol ForOrder(MobileReceivingOrderStatus status) => status switch
    {
        MobileReceivingOrderStatus.ReadyForReceiving => new("◇", "К приёмке", DocumentStatusTone.Waiting),
        MobileReceivingOrderStatus.InReceiving => new("○", "В работе", DocumentStatusTone.InProgress),
        MobileReceivingOrderStatus.Received => new("✓", "Принят", DocumentStatusTone.Success),
        _ => new("?", status.ToString(), DocumentStatusTone.Neutral)
    };

    public static DocumentStatusSymbol ForPicking(MobilePickingAssemblyStatus status) => status switch
    {
        MobilePickingAssemblyStatus.Draft => new("◇", "Черновик", DocumentStatusTone.Waiting),
        MobilePickingAssemblyStatus.Preparing => new("○", "Подготовка 1С", DocumentStatusTone.InProgress),
        MobilePickingAssemblyStatus.InProgress => new("○", "В работе", DocumentStatusTone.InProgress),
        MobilePickingAssemblyStatus.Closed => new("✓", "Сборка закрыта", DocumentStatusTone.Success),
        MobilePickingAssemblyStatus.CancellationPending => new("○", "Отменяется", DocumentStatusTone.InProgress),
        MobilePickingAssemblyStatus.Cancelled => new("⊘", "Отменена", DocumentStatusTone.Failure),
        _ => new("", "Неизвестный статус", DocumentStatusTone.Neutral)
    };

    public static DocumentStatusSymbol ForExchange(bool confirmed, bool hasError) =>
        hasError ? new("⚠", "Обмен с 1С требует внимания", DocumentStatusTone.Failure)
        : confirmed ? new("✓", "Обмен с 1С подтверждён", DocumentStatusTone.Success)
        : new("○", "Обмен с 1С ожидается", DocumentStatusTone.InProgress);

    public static DocumentStatusSymbol ForShippingSource(MobilePickingSourceResponse source, bool closed)
    {
        if (closed)
        {
            var status = ForExchange(source.ExchangeStage == MobileShippingExchangeStage.PostConfirmed,
                source.ExchangeError is not null || source.ExchangeStage == MobileShippingExchangeStage.NeedsReview);
            var description = source.ExchangeStage switch
            {
                MobileShippingExchangeStage.PostConfirmed => "Обмен подтверждён",
                MobileShippingExchangeStage.PatchConfirmed => "Ожидается проведение в 1С",
                MobileShippingExchangeStage.NeedsReview => "Требуется решение руководителя",
                _ => "Ожидается запись в 1С"
            };
            return status with { Description = description };
        }

        if (source.LastStartError is not null || source.LastCheckError is not null)
            return new("⚠", "Требуется внимание к документу 1С", DocumentStatusTone.Failure);
        if (source.StartConfirmedAtUtc is not null)
            return new("○", "К отбору подтверждено", DocumentStatusTone.InProgress);
        if (source.LastStartAttemptAtUtc is not null)
            return new("○", "Переход не подтверждён", DocumentStatusTone.InProgress);
        return new("◇", source.Status, DocumentStatusTone.Waiting);
    }

    public static DocumentStatusSymbol ForTransfer(MobileInventoryTransferStatus status) => status switch
    {
        MobileInventoryTransferStatus.Draft => new("◇", "Черновик", DocumentStatusTone.Waiting),
        MobileInventoryTransferStatus.InProgress => new("○", "В работе", DocumentStatusTone.InProgress),
        MobileInventoryTransferStatus.Completed => new("✓", "Завершено", DocumentStatusTone.Success),
        _ => new("", "Неизвестный статус", DocumentStatusTone.Neutral)
    };

    public static DocumentStatusSymbol ForReplenishment(MobileReplenishmentTaskStatus status) => status switch
    {
        MobileReplenishmentTaskStatus.Ordered => new("◇", "Заказана", DocumentStatusTone.Waiting),
        MobileReplenishmentTaskStatus.InProgress => new("○", "В работе", DocumentStatusTone.InProgress),
        MobileReplenishmentTaskStatus.Completed => new("✓", "Завершена", DocumentStatusTone.Success),
        MobileReplenishmentTaskStatus.Cancelled => new("⊘", "Отменена", DocumentStatusTone.Failure),
        _ => new("", "Неизвестный статус", DocumentStatusTone.Neutral)
    };

    public static DocumentStatusSymbol ForInventoryCount(MobileInventoryCountStatus status) => status switch
    {
        MobileInventoryCountStatus.Draft => new("◇", "Черновик", DocumentStatusTone.Waiting),
        MobileInventoryCountStatus.Posted => new("✓", "Проведена", DocumentStatusTone.Success),
        _ => new("", "Неизвестный статус", DocumentStatusTone.Neutral)
    };

    public static DocumentStatusSymbol ForLpn(MobileLicensePlateNumberStatus status) => status switch
    {
        MobileLicensePlateNumberStatus.Available => new("◇", "Доступен", DocumentStatusTone.Waiting),
        MobileLicensePlateNumberStatus.Open => new("○", "Открыт", DocumentStatusTone.InProgress),
        MobileLicensePlateNumberStatus.Closed => new("✓", "Закрыт: приход проведён", DocumentStatusTone.Success),
        MobileLicensePlateNumberStatus.Cancelled => new("⊘", "Отменён", DocumentStatusTone.Failure),
        MobileLicensePlateNumberStatus.Deleted => new("×", "Удалён", DocumentStatusTone.Failure),
        _ => new("?", status.ToString(), DocumentStatusTone.Neutral)
    };

    public static DocumentStatusSymbol ForSku(decimal? plan, decimal? fact)
    {
        if (fact is null) return new("?", "не проверен", DocumentStatusTone.Waiting);
        if (plan is null) return new(string.Empty, "план неизвестен", DocumentStatusTone.Neutral);
        return plan == fact
            ? new("✓", "совпадает с планом", DocumentStatusTone.Success)
            : new("≠", "расходится с планом", DocumentStatusTone.Failure);
    }

    public static DocumentStatusSymbol ForDocumentCheck(bool hasError) => hasError
        ? new("⚠", "Ошибка последней сверки документа 1С", DocumentStatusTone.Failure)
        : new(string.Empty, string.Empty, DocumentStatusTone.Neutral);

    public static Color FactColor(decimal? plan, decimal? fact) =>
        ForSku(plan, fact).TextColor;

    internal static Color ColorFor(DocumentStatusTone tone)
    {
        var dark = Application.Current?.RequestedTheme == AppTheme.Dark;
        return tone switch
        {
            DocumentStatusTone.Waiting => Color.FromArgb(dark ? "#93C5FD" : "#1D4ED8"),
            DocumentStatusTone.InProgress => Color.FromArgb(dark ? "#FFD54F" : "#8A5900"),
            DocumentStatusTone.Success => Color.FromArgb(dark ? "#87DFA2" : "#176B34"),
            DocumentStatusTone.Failure => Color.FromArgb(dark ? "#FF8A80" : "#B3261E"),
            _ => dark ? Colors.White : Colors.Black
        };
    }

    internal static FontAttributes FontForGlyph(string glyph) =>
        glyph is "\u25c7" or "\u25cb" or "\u2298"
            ? FontAttributes.Bold : FontAttributes.None;

    public static string FactText(decimal? plan, decimal? fact)
    {
        if (fact is null) return "?";
        var symbol = ForSku(plan, fact).Glyph;
        return string.IsNullOrEmpty(symbol) ? $"{fact:0.###}" : $"{symbol} {fact:0.###}";
    }

    public static string FactDescription(decimal? plan, decimal? fact) => fact is null
        ? "Факт не проверен"
        : $"Факт {fact:0.###}, {ForSku(plan, fact).Description}";
}
