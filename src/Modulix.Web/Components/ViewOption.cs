namespace Modulix.Web.Components;

/// <summary>Liste görünümü seçeneği (ViewSelector / ViewTabs); <c>Icon</c> verilirse sekmede metnin önünde, <c>Count</c> verilirse arkasında sayaç olarak çizilir (yalnızca ViewTabs).</summary>
public sealed record ViewOption(string Key, string Label, string? Group = null, string? Icon = null, int? Count = null);
