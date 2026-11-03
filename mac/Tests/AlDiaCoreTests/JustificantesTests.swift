import Foundation
import Testing
@testable import AlDiaCore

private func fecha(_ año: Int, _ mes: Int, _ dia: Int) -> Date {
    Calendar.fiscal.date(from: DateComponents(year: año, month: mes, day: dia))!
}

/// Justificante de un 303 con datos ficticios y la misma disposición que el de la sede de la AEAT:
/// cada número de casilla a la izquierda de su importe, en la misma línea.
private func justificante303(resultado: String = "315,00", extra: [PalabraPDF] = []) -> [PaginaPDF] {
    let portada = PaginaPDF(texto: """
        INFORMACIÓN DE LA PRESENTACIÓN DE LA DECLARACIÓN
        Modelo 303
        Presentación realizada el: 14-10-2026 a las 13:16:57
        Código Seguro de Verificación: ABCDEFGH12345678
        Número de justificante: 3030000000001
        """, palabras: [])
    var palabras = [
        // Fila del 21 %: casillas 07, 08 y 09 con base, tipo y cuota
        PalabraPDF("07", x: 297, y: 337.6), PalabraPDF("1.500,00", x: 356, y: 335.9),
        PalabraPDF("08", x: 397, y: 337.6), PalabraPDF("21,00", x: 425, y: 335.9),
        PalabraPDF("09", x: 461, y: 337.6), PalabraPDF("315,00", x: 529, y: 335.9),
        // Fórmula del total: números de casilla sin importe y la casilla 27 con el suyo
        PalabraPDF("03", x: 192, y: 215.4), PalabraPDF("09", x: 252, y: 215.4),
        PalabraPDF("27", x: 460, y: 215.4), PalabraPDF("315,00", x: 528, y: 213.6),
        PalabraPDF("28", x: 360, y: 180.6), PalabraPDF("29", x: 460, y: 180.6),
        PalabraPDF("45", x: 460, y: 54.5),
        PalabraPDF("46", x: 460, y: 28.1), PalabraPDF(resultado, x: 528, y: 25.8),
        PalabraPDF("71", x: 460, y: 300), PalabraPDF(resultado, x: 528, y: 298),
    ]
    palabras += extra
    let liquidacion = PaginaPDF(texto: "Modelo\n303\nEjercicio 2026 3T\n", palabras: palabras)
    return [portada, liquidacion]
}

@Suite struct LectorJustificanteTests {
    @Test func leeLaPresentacionYLasCasillas() throws {
        let m = try #require(LectorJustificante.analizar(justificante303()))
        #expect(m.modelo == "303")
        #expect(m.ejercicio == 2026)
        #expect(m.periodo == "3T")
        #expect(m.trimestre == Trimestre(ejercicio: 2026, numero: 3))
        #expect(m.fechaPresentacion == fecha(2026, 10, 14))
        #expect(m.csv == "ABCDEFGH12345678")
        #expect(m.numeroJustificante == "3030000000001")
        #expect(m.referencia == "Nº 3030000000001 · CSV ABCDEFGH12345678")
        #expect(m.casillas["07"] == 1500)
        #expect(m.casillas["08"] == 21)
        #expect(m.casillas["09"] == 315)
        #expect(m.casillas["27"] == 315)
        #expect(m.casillas["29"] == nil)
        #expect(m.resultado == 315)
        #expect(m.sentido == .ingresar)
    }

    @Test func resultadoNegativo() throws {
        let compensar = try #require(LectorJustificante.analizar(justificante303(resultado: "-42,10")))
        #expect(compensar.resultado == Decimal(string: "-42.10"))
        #expect(compensar.sentido == .compensar)

        let devolver = try #require(LectorJustificante.analizar(justificante303(
            resultado: "-42,10", extra: [PalabraPDF("73", x: 400, y: 500), PalabraPDF("42,10", x: 480, y: 499)])))
        #expect(devolver.sentido == .devolver)
    }

    @Test func periodoSeparadoDelRotulo() throws {
        // El texto trae «Ejercicio Período» en una línea y los valores en otra
        let paginas = [PaginaPDF(texto: "Modelo 303\nDevengo (2) Ejercicio Período\n", palabras: [
            PalabraPDF("Ejercicio", x: 380, y: 720), PalabraPDF("2026", x: 450, y: 706), PalabraPDF("2T", x: 505, y: 706),
        ])]
        let m = try #require(LectorJustificante.analizar(paginas))
        #expect(m.ejercicio == 2026)
        #expect(m.periodo == "2T")
    }

    @Test func ignoraOtrosPDF() {
        #expect(LectorJustificante.analizar([PaginaPDF(texto: "Factura 2026-001", palabras: [])]) == nil)
    }

    @Test func comparaConLoCalculado() throws {
        let m = try #require(LectorJustificante.analizar(justificante303(resultado: "304,50", extra: [
            PalabraPDF("28", x: 360, y: 180.6), PalabraPDF("50,00", x: 428, y: 179),
            PalabraPDF("29", x: 460, y: 180.6), PalabraPDF("10,50", x: 533, y: 179),
            PalabraPDF("45", x: 460, y: 54.5), PalabraPDF("10,50", x: 533, y: 52.9),
        ])))
        let t = Trimestre(ejercicio: 2026, numero: 3)
        let ingresos = [DatosIngreso(fecha: fecha(2026, 8, 31), base: 1500, tipoIVA: 21, cuotaIVA: 315, retencion: 225)]
        let filas = Comprobacion303.comparar(m, con: Liquidacion303(trimestre: t, ingresos: ingresos, gastos: []))
        let porCasilla = Dictionary(uniqueKeysWithValues: filas.map { ($0.casilla, $0) })
        #expect(porCasilla["09"]?.cuadra == true)
        #expect(porCasilla["27"]?.cuadra == true)
        // Falta registrar el gasto que el gestor dedujo
        #expect(porCasilla["29"]?.declarado == Decimal(string: "10.50"))
        #expect(porCasilla["29"]?.calculado == 0)
        #expect(porCasilla["46"]?.cuadra == false)
    }
}
