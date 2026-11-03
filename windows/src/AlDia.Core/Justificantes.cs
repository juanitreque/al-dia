using System.Globalization;
using System.Text.RegularExpressions;

namespace AlDia.Core;

// MARK: Lectura de justificantes de la AEAT (modelos 303 y 130 presentados)

/// <summary>Palabra de un PDF con su posición (origen abajo a la izquierda, en puntos).</summary>
public sealed record PalabraPDF(string Texto, double X, double Y);

/// <summary>Página de un PDF: su texto corrido y sus palabras con posición.</summary>
public sealed record PaginaPDF(string Texto, IReadOnlyList<PalabraPDF> Palabras);

public enum SentidoResultado { Ingresar, Compensar, Devolver, Negativa }

/// <summary>Datos de una declaración leídos de su justificante de presentación.</summary>
public sealed record ModeloLeido(
    string Modelo, int Ejercicio, string Periodo, DateOnly? FechaPresentacion, string Csv, string NumeroJustificante,
    IReadOnlyDictionary<string, decimal> Casillas, bool SinActividad)
{
    /// <summary>Resultado final de la declaración (303: casilla 71; 130: casilla 19).</summary>
    public decimal? Resultado => Modelo switch
    {
        "303" => Casilla("71") ?? Casilla("69") ?? Casilla("46"),
        "130" => Casilla("19") ?? Casilla("17") ?? Casilla("07"),
        _ => null,
    };

    public decimal? Casilla(string c) => Casillas.TryGetValue(c, out var v) ? v : null;

    public SentidoResultado Sentido
    {
        get
        {
            if (Resultado is not { } r || SinActividad) return SentidoResultado.Negativa;
            if (r > 0) return SentidoResultado.Ingresar;
            if (r == 0 || Modelo == "130") return SentidoResultado.Negativa;
            return Casillas.ContainsKey("73") ? SentidoResultado.Devolver : SentidoResultado.Compensar;
        }
    }

    /// <summary>Texto para el campo «Justificante».</summary>
    public string Referencia => string.Join(" · ", new[]
    {
        NumeroJustificante.Length > 0 ? $"Nº {NumeroJustificante}" : null,
        Csv.Length > 0 ? $"CSV {Csv}" : null,
    }.OfType<string>());

    public Trimestre? Trimestre =>
        Periodo.Length == 2 && Periodo[1] == 'T' && Periodo[0] is >= '1' and <= '4' ? new Trimestre(Ejercicio, Periodo[0] - '0') : null;
}

public static class LectorJustificante
{
    private static readonly Regex Importe = new(@"^-?\d{1,3}(?:\.\d{3})*,\d{2}$");
    private static readonly Regex Casilla = new(@"^\d{2,3}$");

    /// <summary>Lee un justificante de presentación de la sede de la AEAT. Devuelve null si no lo es.
    /// Cada casilla lleva su número impreso y el importe a su derecha en la misma línea:
    /// el importe se asigna a la casilla más cercana por la izquierda.</summary>
    public static ModeloLeido? Analizar(IReadOnlyList<PaginaPDF> paginas)
    {
        var texto = string.Join("\n", paginas.Select(p => p.Texto));
        var modelo = Regex.Match(texto, @"Modelo\s+(\d{3})");
        if (!modelo.Success || Periodo(texto, paginas) is not var (ejercicio, periodo)) return null;

        DateOnly? fecha = null;
        var f = Regex.Match(texto, @"Presentación realizada el:\s*(\d{2})-(\d{2})-(\d{4})");
        if (f.Success && DateOnly.TryParseExact($"{f.Groups[1]}-{f.Groups[2]}-{f.Groups[3]}", "dd-MM-yyyy",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            fecha = d;

        var casillas = new Dictionary<string, decimal>();
        foreach (var pagina in paginas)
        {
            var etiquetas = pagina.Palabras.Where(p => Casilla.IsMatch(p.Texto)).ToList();
            foreach (var valor in pagina.Palabras.Where(p => Importe.IsMatch(p.Texto)))
            {
                var etiqueta = etiquetas.Where(e => Math.Abs(e.Y - valor.Y) < 4.5 && e.X < valor.X).MaxBy(e => e.X);
                if (etiqueta is not null && !casillas.ContainsKey(etiqueta.Texto) && AlDia.Core.Importe.Parse(valor.Texto) is { } v)
                    casillas[etiqueta.Texto] = v;
            }
        }

        return new ModeloLeido(
            modelo.Groups[1].Value, ejercicio, periodo, fecha,
            Regex.Match(texto, @"Código Seguro de Verificación:\s*([A-Z0-9]+)").Groups[1].Value,
            Regex.Match(texto, @"Número de justificante:\s*(\d+)").Groups[1].Value,
            casillas, Regex.IsMatch(texto, @"Sin actividad\s*\n?\s*X"));
    }

    /// <summary>"Ejercicio 2026 1T"; si el texto no lo trae seguido, la palabra del periodo («1T», «0A»)
    /// y el año más cercano a ella en la página.</summary>
    private static (int, string)? Periodo(string texto, IReadOnlyList<PaginaPDF> paginas)
    {
        var m = Regex.Match(texto, @"Ejercicio\s+(\d{4})\s+([1-4]T|0A)\b");
        if (m.Success) return (int.Parse(m.Groups[1].Value), m.Groups[2].Value);
        foreach (var pagina in paginas)
        {
            if (pagina.Palabras.FirstOrDefault(p => Regex.IsMatch(p.Texto, @"^([1-4]T|0A)$")) is not { } periodo) continue;
            var año = pagina.Palabras.Where(p => Regex.IsMatch(p.Texto, @"^20\d{2}$"))
                .MinBy(p => Math.Abs(p.Y - periodo.Y) * 4 + Math.Abs(p.X - periodo.X));
            if (año is not null) return (int.Parse(año.Texto), periodo.Texto);
        }
        return null;
    }
}

// MARK: Comparación con lo calculado

public sealed record CasillaComparada(string Casilla, string Concepto, decimal Declarado, decimal Calculado)
{
    public bool Cuadra => Declarado == Calculado;
}

public static class Comprobacion303
{
    /// <summary>Casillas principales del 303 presentado frente a la liquidación calculada con los datos registrados.</summary>
    public static List<CasillaComparada> Comparar(ModeloLeido leido, Liquidacion303 l)
    {
        var filas = new List<CasillaComparada>();
        void Fila(string c, string concepto, decimal calculado) =>
            filas.Add(new CasillaComparada(c, concepto, leido.Casilla(c) ?? 0, calculado));
        foreach (var (tipo, @base, cuota) in new[] { (4m, "01", "03"), (10m, "04", "06"), (21m, "07", "09") })
        {
            var d = l.Devengos.FirstOrDefault(x => x.Tipo == tipo);
            if (d is null && leido.Casilla(@base) is null && leido.Casilla(cuota) is null) continue;
            Fila(@base, $"Base imponible al {tipo:0} %", d?.Base ?? 0);
            Fila(cuota, $"Cuota devengada al {tipo:0} %", d?.Cuota ?? 0);
        }
        if (leido.Casilla("12") is not null || leido.Casilla("13") is not null)
        {
            Fila("12", "Base con inversión del sujeto pasivo", 0);
            Fila("13", "Cuota con inversión del sujeto pasivo", 0);
        }
        Fila("27", "Total cuota devengada", l.TotalDevengado);
        Fila("28", "Base deducible operaciones corrientes", l.BaseCorrientes);
        Fila("29", "Cuota deducible operaciones corrientes", l.CuotaCorrientes);
        if (leido.Casilla("31") is not null || l.CuotaInversion > 0)
        {
            Fila("30", "Base bienes de inversión", l.BaseInversion);
            Fila("31", "Cuota deducible bienes de inversión", l.CuotaInversion);
        }
        Fila("45", "Total a deducir", l.TotalDeducir);
        Fila("46", "Resultado régimen general", l.Resultado);
        return filas;
    }

    /// <summary>Causas probables de las diferencias, en lenguaje llano.</summary>
    public static List<string> Explicar(IReadOnlyList<CasillaComparada> filas)
    {
        var textos = new List<string>();
        CasillaComparada? V(string c) => filas.FirstOrDefault(f => f.Casilla == c);
        string E(decimal v) => v.ToString("#,##0.00 €", CultureInfo.GetCultureInfo("es-ES"));
        if (V("09") is { Cuadra: false })
            textos.Add("El IVA repercutido no coincide: revisa que estén registradas todas las facturas emitidas del trimestre y que ninguna siga en borrador.");
        if (V("29") is { } c29 && c29.Declarado > c29.Calculado)
            textos.Add($"El gestor dedujo {E(c29.Declarado)} de IVA soportado y en Al Día hay {E(c29.Calculado)}: faltan gastos por registrar en este trimestre.");
        else if (V("29") is { } d29 && d29.Declarado < d29.Calculado)
            textos.Add("En Al Día hay más IVA deducible que el presentado: revisa si algún gasto no tiene factura completa o no es deducible.");
        if (V("13") is { Declarado: not 0 } c13)
            textos.Add($"Hay {E(c13.Declarado)} por inversión del sujeto pasivo (compras a proveedores extranjeros): el gestor lo declara como devengado y como deducible, así que no cambia el resultado. Al Día aún no lo calcula.");
        if (filas.Count > 0 && filas.All(f => f.Cuadra))
            textos.Add("Todas las casillas coinciden con lo calculado en Al Día.");
        return textos;
    }
}
