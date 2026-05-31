namespace Atrium.Components;

public sealed record DataPage<TItem>(IReadOnlyList<TItem> Items, bool HasMore);

/// <summary>A column of <see cref="DataGrid{TItem}"/>. <c>Value</c> yields display text (rendered encoded).</summary>
public sealed record GridColumn<TItem>(string Header, Func<TItem, string?> Value);
