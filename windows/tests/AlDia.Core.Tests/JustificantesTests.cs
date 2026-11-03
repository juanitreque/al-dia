using AlDia.Core;

namespace AlDia.Core.Tests;

public class LectorJustificanteTests
{
    /// <summary>Justificante de un 303 con datos ficticios y la misma disposición que el de la sede de la AEAT.</summary>
    private static List<PaginaPDF> Justificante303(string resultado = "315,00", params PalabraPDF[] extra)
    {
        var portada = new PaginaPDF("""
            INFORMACIÓN DE LA PRESENTACIÓN DE LA DECLARACIÓN
            Modelo 303
            Presentación realizada el: 14-10-2026 a las 13:16:57
            Código Seguro de Verificación: ABCDEFGH12345678
            Número de justificante: 3030000000001
            """, []);
        var palabras = new List<PalabraPDF>
        {
            new("07", 297, 337.6), new("1.500,00", 356, 335.9),
            new("08", 397, 337.6), new("21,00", 425, 335.9),
            new("09", 461, 337.6), new("315,00", 529, 335.9),
            new("03", 192, 215.4), new("09", 252, 215.4),
            new("27", 460, 215.4), new("315,00", 528, 213.6),
            new("28", 360, 180.6), new("29", 460, 180.6), new("45", 460, 54.5),
            new("46", 460, 28.1), new(resultado, 528, 25.8),
            new("71", 460, 300), new(resultado, 528, 298),
        };
        palabras.AddRange(extra);
        return [portada, new PaginaPDF("Modelo\n303\nEjercicio 2026 3T\n", palabras)];
    }

    [Fact]
    public void LeeLaPresentacionYLasCasillas()
    {
        var m = LectorJustificante.Analizar(Justificante303());
        Assert.NotNull(m);
        Assert.Equal("303", m.Modelo);
        Assert.Equal(2026, m.Ejercicio);
        Assert.Equal("3T", m.Periodo);
        Assert.Equal(new Trimestre(2026, 3), m.Trimestre);
        Assert.Equal(new DateOnly(2026, 10, 14), m.FechaPresentacion);
        Assert.Equal("Nº 3030000000001 · CSV ABCDEFGH12345678", m.Referencia);
        Assert.Equal(1500, m.Casilla("07"));
        Assert.Equal(21, m.Casilla("08"));
        Assert.Equal(315, m.Casilla("09"));
        Assert.Equal(315, m.Casilla("27"));
        Assert.Null(m.Casilla("29"));
        Assert.Equal(315, m.Resultado);
        Assert.Equal(SentidoResultado.Ingresar, m.Sentido);
    }

    [Fact]
    public void ResultadoNegativo()
    {
        var compensar = LectorJustificante.Analizar(Justificante303("-42,10"))!;
        Assert.Equal(-42.10m, compensar.Resultado);
        Assert.Equal(SentidoResultado.Compensar, compensar.Sentido);
        var devolver = LectorJustificante.Analizar(Justificante303("-42,10", new PalabraPDF("73", 400, 500), new PalabraPDF("42,10", 480, 499)))!;
        Assert.Equal(SentidoResultado.Devolver, devolver.Sentido);
    }

    [Fact]
    public void PeriodoSeparadoDelRotulo()
    {
        // El texto trae «Ejercicio Período» en una línea y los valores en otra
        var paginas = new List<PaginaPDF>
        {
            new("Modelo 303\nDevengo (2) Ejercicio Período\n", [new("Ejercicio", 380, 720), new("2026", 450, 706), new("2T", 505, 706)]),
        };
        var m = LectorJustificante.Analizar(paginas)!;
        Assert.Equal(2026, m.Ejercicio);
        Assert.Equal("2T", m.Periodo);
    }

    [Fact]
    public void IgnoraOtrosPdf() => Assert.Null(LectorJustificante.Analizar([new PaginaPDF("Factura 2026-001", [])]));

    [Fact]
    public void ComparaConLoCalculado()
    {
        var m = LectorJustificante.Analizar(Justificante303("304,50",
            new PalabraPDF("28", 360, 180.6), new PalabraPDF("50,00", 428, 179),
            new PalabraPDF("29", 460, 180.6), new PalabraPDF("10,50", 533, 179),
            new PalabraPDF("45", 460, 54.5), new PalabraPDF("10,50", 533, 52.9)))!;
        var l = new Liquidacion303(new Trimestre(2026, 3), [new DatosIngreso(new DateOnly(2026, 8, 31), 1500, 21, 315, 225)], []);
        var filas = Comprobacion303.Comparar(m, l).ToDictionary(f => f.Casilla);
        Assert.True(filas["09"].Cuadra);
        Assert.True(filas["27"].Cuadra);
        Assert.Equal(10.50m, filas["29"].Declarado);
        Assert.Equal(0, filas["29"].Calculado);
        Assert.False(filas["46"].Cuadra);
        Assert.Contains(Comprobacion303.Explicar(filas.Values.ToList()), t => t.Contains("faltan gastos"));
    }
}
