namespace Modulix.Web.Components;

/// <summary>Grafik bileşenlerinin ortak veri öğesi: etiket ve değer. <c>Tone</c> yalnızca <see cref="BarChart"/> çubuğunun renk sınıfıdır; verilmezse sıra rengi kullanılır.</summary>
public sealed record ChartSlice(string Label, decimal Value, string? Tone = null);

/// <summary>Çizgi grafiğinin bir serisi: ad ve kategori sırasıyla değerler (yoksa null).</summary>
public sealed record LineSeries(string Name, IReadOnlyList<decimal?> Values);
