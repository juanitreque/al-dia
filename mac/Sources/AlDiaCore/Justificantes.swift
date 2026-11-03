import Foundation

// MARK: - Lectura de justificantes de la AEAT (modelos 303 y 130 presentados)

/// Palabra de un PDF con su posición (origen abajo a la izquierda, en puntos).
public struct PalabraPDF: Sendable {
    public var texto: String
    public var x: Double
    public var y: Double

    public init(_ texto: String, x: Double, y: Double) {
        self.texto = texto
        self.x = x
        self.y = y
    }
}

/// Página de un PDF: su texto corrido y sus palabras con posición.
public struct PaginaPDF: Sendable {
    public var texto: String
    public var palabras: [PalabraPDF]

    public init(texto: String, palabras: [PalabraPDF]) {
        self.texto = texto
        self.palabras = palabras
    }
}

public enum SentidoResultado: String, Sendable {
    case ingresar, compensar, devolver, negativa
}

/// Datos de una declaración leídos de su justificante de presentación.
public struct ModeloLeido: Sendable {
    public var modelo: String
    public var ejercicio: Int
    /// "1T"…"4T" o "0A" para anuales.
    public var periodo: String
    public var fechaPresentacion: Date?
    public var csv: String
    public var numeroJustificante: String
    /// Importe de cada casilla, por su número ("07", "27", "71"…).
    public var casillas: [String: Decimal]
    public var sinActividad: Bool

    /// Resultado final de la declaración (303: casilla 71; 130: casilla 19).
    public var resultado: Decimal? {
        switch modelo {
        case "303": casillas["71"] ?? casillas["69"] ?? casillas["46"]
        case "130": casillas["19"] ?? casillas["17"] ?? casillas["07"]
        default: nil
        }
    }

    public var sentido: SentidoResultado {
        guard let r = resultado, !sinActividad else { return .negativa }
        if r > 0 { return .ingresar }
        if r == 0 || modelo == "130" { return .negativa }
        return casillas["73"] != nil ? .devolver : .compensar
    }

    /// Texto para el campo «Justificante».
    public var referencia: String {
        [numeroJustificante.isEmpty ? nil : "Nº \(numeroJustificante)", csv.isEmpty ? nil : "CSV \(csv)"]
            .compactMap { $0 }.joined(separator: " · ")
    }

    public var trimestre: Trimestre? {
        guard periodo.hasSuffix("T"), let n = Int(periodo.dropLast()), (1...4).contains(n) else { return nil }
        return Trimestre(ejercicio: ejercicio, numero: n)
    }
}

public enum LectorJustificante {
    private static let importe = #"^-?\d{1,3}(?:\.\d{3})*,\d{2}$"#
    private static let casilla = #"^\d{2,3}$"#

    /// Lee un justificante de presentación de la sede de la AEAT. Devuelve nil si no lo es.
    /// Cada casilla lleva su número impreso y el importe a su derecha en la misma línea:
    /// el importe se asigna a la casilla más cercana por la izquierda.
    public static func analizar(_ paginas: [PaginaPDF]) -> ModeloLeido? {
        let texto = paginas.map(\.texto).joined(separator: "\n")
        guard let modelo = grupos(#"Modelo\s+(\d{3})"#, texto)?.first,
              let (ejercicio, periodo) = periodo(texto, paginas)
        else { return nil }

        var fecha: Date?
        if let f = grupos(#"Presentación realizada el:\s*(\d{2})-(\d{2})-(\d{4})"#, texto),
           let d = Int(f[0]), let m = Int(f[1]), let a = Int(f[2]) {
            fecha = Calendar.fiscal.date(from: DateComponents(year: a, month: m, day: d))
        }

        var casillas: [String: Decimal] = [:]
        for pagina in paginas {
            let etiquetas = pagina.palabras.filter { coincide(casilla, $0.texto) }
            for valor in pagina.palabras where coincide(importe, valor.texto) {
                let etiqueta = etiquetas
                    .filter { abs($0.y - valor.y) < 4.5 && $0.x < valor.x }
                    .max { $0.x < $1.x }
                if let e = etiqueta, casillas[e.texto] == nil, let v = Importe.parse(valor.texto) {
                    casillas[e.texto] = v
                }
            }
        }

        return ModeloLeido(
            modelo: modelo,
            ejercicio: ejercicio,
            periodo: periodo,
            fechaPresentacion: fecha,
            csv: grupos(#"Código Seguro de Verificación:\s*([A-Z0-9]+)"#, texto)?.first ?? "",
            numeroJustificante: grupos(#"Número de justificante:\s*(\d+)"#, texto)?.first ?? "",
            casillas: casillas,
            sinActividad: texto.range(of: #"Sin actividad\s*\n?\s*X"#, options: .regularExpression) != nil
        )
    }

    /// "Ejercicio 2026 1T"; si el texto no lo trae seguido, la palabra del periodo («1T», «0A»)
    /// y el año más cercano a ella en la página.
    private static func periodo(_ texto: String, _ paginas: [PaginaPDF]) -> (Int, String)? {
        if let g = grupos(#"Ejercicio\s+(\d{4})\s+([1-4]T|0A)\b"#, texto), let a = Int(g[0]) { return (a, g[1]) }
        for pagina in paginas {
            guard let p = pagina.palabras.first(where: { coincide(#"^([1-4]T|0A)$"#, $0.texto) }) else { continue }
            let año = pagina.palabras.filter { coincide(#"^20\d{2}$"#, $0.texto) }
                .min { abs($0.y - p.y) * 4 + abs($0.x - p.x) < abs($1.y - p.y) * 4 + abs($1.x - p.x) }
            if let año, let a = Int(año.texto) { return (a, p.texto) }
        }
        return nil
    }

    private static func coincide(_ patron: String, _ texto: String) -> Bool {
        texto.range(of: patron, options: .regularExpression) != nil
    }

    private static func grupos(_ patron: String, _ texto: String) -> [String]? {
        guard let regex = try? NSRegularExpression(pattern: patron),
              let m = regex.firstMatch(in: texto, range: NSRange(texto.startIndex..., in: texto))
        else { return nil }
        return (1..<m.numberOfRanges).map { i in Range(m.range(at: i), in: texto).map { String(texto[$0]) } ?? "" }
    }
}

// MARK: - Comparación con lo calculado

public struct CasillaComparada: Sendable, Identifiable {
    public var casilla: String
    public var concepto: String
    public var declarado: Decimal
    public var calculado: Decimal
    public var id: String { casilla }
    public var cuadra: Bool { declarado == calculado }
}

public enum Comprobacion303 {
    /// Casillas principales del 303 presentado frente a la liquidación calculada con los datos registrados.
    public static func comparar(_ leido: ModeloLeido, con l: Liquidacion303) -> [CasillaComparada] {
        var filas: [CasillaComparada] = []
        func fila(_ c: String, _ concepto: String, _ calculado: Decimal) {
            filas.append(CasillaComparada(casilla: c, concepto: concepto, declarado: leido.casillas[c] ?? 0, calculado: calculado))
        }
        for (tipo, base, cuota) in [(Decimal(4), "01", "03"), (10, "04", "06"), (21, "07", "09")] {
            let d = l.devengos.first { $0.tipo == tipo }
            if d != nil || leido.casillas[base] != nil || leido.casillas[cuota] != nil {
                fila(base, "Base imponible al \(tipo) %", d?.base ?? 0)
                fila(cuota, "Cuota devengada al \(tipo) %", d?.cuota ?? 0)
            }
        }
        if leido.casillas["12"] != nil || leido.casillas["13"] != nil {
            fila("12", "Base con inversión del sujeto pasivo", 0)
            fila("13", "Cuota con inversión del sujeto pasivo", 0)
        }
        fila("27", "Total cuota devengada", l.totalDevengado)
        fila("28", "Base deducible operaciones corrientes", l.baseCorrientes)
        fila("29", "Cuota deducible operaciones corrientes", l.cuotaCorrientes)
        if leido.casillas["31"] != nil || l.cuotaInversion > 0 {
            fila("30", "Base bienes de inversión", l.baseInversion)
            fila("31", "Cuota deducible bienes de inversión", l.cuotaInversion)
        }
        fila("45", "Total a deducir", l.totalDeducir)
        fila("46", "Resultado régimen general", l.resultado)
        return filas
    }
}
