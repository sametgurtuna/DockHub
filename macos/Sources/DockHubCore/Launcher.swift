import Foundation

/// Hizli baslaticinin hesap makinesi: + - * / ^, parantez, yuzde ("200*15%"), sqrt ve pi. Ondalik ayirici "." da ","
/// da olabilir. Windows karsiligi: Core/LauncherMath.cs (ayni testler).
public enum LauncherMath {
    /// Ifadeyi hesaplar; metin bir hesap degilse nil.
    public static func evaluate(_ text: String) -> Double? {
        var input = text.trimmingCharacters(in: .whitespaces)
        while input.hasPrefix("=") { input.removeFirst() }
        input = input.replacingOccurrences(of: "×", with: "*").replacingOccurrences(of: "÷", with: "/")
            .replacingOccurrences(of: " ", with: "")
        // Tek bir sayi ya da kelime gosterilecek bir hesap degildir.
        guard input.contains(where: \.isNumber),
              input.contains(where: { "+-*/^%(".contains($0) || $0.isLetter }),
              input.count <= 200 else { return nil }
        var parser = Parser(Array(input))
        guard let value = try? parser.expression(), parser.atEnd, value.isFinite else { return nil }
        return value
    }

    public static func format(_ value: Double, locale: Locale = .current) -> String {
        let formatter = NumberFormatter()
        formatter.locale = locale
        if abs(value) >= 1e15 || (abs(value) < 1e-6 && value != 0) {
            formatter.numberStyle = .scientific
            formatter.maximumSignificantDigits = 10
            return formatter.string(from: NSNumber(value: value)) ?? String(value)
        }
        formatter.numberStyle = .decimal
        formatter.maximumFractionDigits = 10
        return formatter.string(from: NSNumber(value: value)) ?? String(value)
    }

    private struct Failure: Error {}

    private struct Parser {
        let s: [Character]
        var i = 0
        init(_ s: [Character]) { self.s = s }

        var atEnd: Bool { i >= s.count }
        var peek: Character { i < s.count ? s[i] : "\0" }

        mutating func expression() throws -> Double {
            var value = try term()
            while peek == "+" || peek == "-" {
                let op = s[i]; i += 1
                let right = try term()
                value = op == "+" ? value + right : value - right
            }
            return value
        }

        mutating func term() throws -> Double {
            var value = try factor()
            while "*/xX".contains(peek) && peek != "\0" {
                let op = s[i]; i += 1
                let right = try factor()
                if op == "/" {
                    if right == 0 { throw Failure() }
                    value /= right
                } else {
                    value *= right
                }
            }
            return value
        }

        mutating func factor() throws -> Double {
            let value = try unary()
            if peek == "^" {
                i += 1
                let exponent = try factor() // saga baglanir
                return pow(value, exponent)
            }
            return value
        }

        mutating func unary() throws -> Double {
            if peek == "-" {
                i += 1
                let inner = try unary()
                return -inner
            }
            if peek == "+" { i += 1; return try unary() }
            var value = try primary()
            while peek == "%" { i += 1; value /= 100 }
            return value
        }

        mutating func primary() throws -> Double {
            if peek == "(" {
                i += 1
                let inner = try expression()
                try expect(")")
                return inner
            }
            if peek.isLetter {
                let start = i
                while peek.isLetter { i += 1 }
                switch String(s[start..<i]).lowercased() {
                case "pi":
                    return Double.pi
                case "sqrt", "karekök":
                    try expect("(")
                    let arg = try expression()
                    try expect(")")
                    if arg < 0 { throw Failure() }
                    return arg.squareRoot()
                default:
                    throw Failure()
                }
            }
            return try number()
        }

        mutating func number() throws -> Double {
            let start = i
            while peek.isASCII && (peek.isNumber || peek == "." || peek == ",") { i += 1 }
            guard start != i else { throw Failure() }
            let text = String(s[start..<i]).replacingOccurrences(of: ",", with: ".")
            guard text.filter({ $0 == "." }).count <= 1, let value = Double(text) else { throw Failure() }
            return value
        }

        mutating func expect(_ c: Character) throws {
            guard peek == c else { throw Failure() }
            i += 1
        }
    }
}

/// Baslaticidaki bir ogenin yazilana ne kadar uydugu (0 = hic). Windows karsiligi: Core/LauncherMath.cs LauncherMatch.
public enum LauncherMatch {
    private static let options: String.CompareOptions = [.caseInsensitive, .diacriticInsensitive]

    public static func score(_ title: String, keywords: String? = nil, query: String) -> Int {
        if query.isEmpty { return 1 }
        guard let range = title.range(of: query, options: options) else {
            if let keywords, !keywords.isEmpty, keywords.range(of: query, options: options) != nil { return 45 }
            return isSubsequence(title, query) ? 30 : 0
        }
        if range.lowerBound == title.startIndex { return 100 }
        let before = title[title.index(before: range.lowerBound)]
        return before.isWhitespace || "-_(.".contains(before) ? 80 : 60
    }

    /// "vsc", "Visual Studio Code"ya uyar: yazilan her harf sirayla gecer.
    private static func isSubsequence(_ title: String, _ query: String) -> Bool {
        guard query.count >= 2 else { return false }
        var rest = Substring(title)
        for q in query where !q.isWhitespace {
            guard let index = rest.firstIndex(where: { String($0).compare(String(q), options: options) == .orderedSame }) else {
                return false
            }
            rest = rest[rest.index(after: index)...]
        }
        return true
    }
}

public enum UnitKind: Sendable { case length, weight, temperature, volume, speed, data }

/// Bir birim: simgesi ve turunun temel birimine nasil cevrildigi (deger × factor + offset).
public struct UnitInfo: Equatable, Sendable {
    public let symbol: String
    public let kind: UnitKind
    public let factor: Double
    public let offset: Double
}

/// Baslaticida birim cevirme: uzunluk, agirlik, sicaklik, hacim, hiz ve veri boyutu; Ingilizce, Turkce, Almanca ya da
/// Ispanyolca yazilir ("10 km to mi", "10 km kaç mil", "10 km in Meilen", "10 km a millas").
/// Windows karsiligi: Core/LauncherUnits.cs (ayni birimler ve testler).
public enum LauncherUnits {
    public struct Conversion: Equatable, Sendable {
        public let value: Double
        public let from: UnitInfo
        public let to: UnitInfo
    }

    private static let separators: Set<String> = ["to", "in", "into", "as", "=", "->", "→", "kaç", "kac", "nach", "en", "a"]
    private static let trailing: Set<String> = ["eder", "yapar", "?"]

    /// Metni ayirici kelimelerden bolmenin her yolu, bastan sona: "5 in in cm" hem ("in", "in cm") hem ("in", "cm") okunur.
    private static func readings(_ text: String) -> [(amount: Double, from: String, to: String)] {
        let trimmed = text.trimmingCharacters(in: .whitespaces)
        var index = trimmed.startIndex
        if index < trimmed.endIndex, trimmed[index] == "-" || trimmed[index] == "+" { index = trimmed.index(after: index) }
        let digitsStart = index
        while index < trimmed.endIndex, trimmed[index].isASCII, trimmed[index].isNumber { index = trimmed.index(after: index) }
        guard index > digitsStart else { return [] }
        if index < trimmed.endIndex, trimmed[index] == "." || trimmed[index] == "," {
            let after = trimmed.index(after: index)
            var end = after
            while end < trimmed.endIndex, trimmed[end].isASCII, trimmed[end].isNumber { end = trimmed.index(after: end) }
            if end > after { index = end }
        }
        guard let amount = Double(trimmed[..<index].replacingOccurrences(of: ",", with: ".")) else { return [] }
        var rest = String(trimmed[index...]).trimmingCharacters(in: .whitespaces)
        while rest.hasSuffix("?") || rest.hasSuffix(" ") { rest.removeLast() }
        var words = rest.split(separator: " ", omittingEmptySubsequences: true).map(String.init)
        while let last = words.last, trailing.contains(last.lowercased()) { words.removeLast() }
        guard words.count >= 3 else { return [] }
        var out: [(amount: Double, from: String, to: String)] = []
        for i in 1..<(words.count - 1) where separators.contains(words[i].lowercased()) {
            out.append((amount: amount, from: words[..<i].joined(separator: " "), to: words[(i + 1)...].joined(separator: " ")))
        }
        return out
    }

    public static func find(_ name: String) -> UnitInfo? { units[normalize(name)] }

    /// Ayni turden iki birim arasinda yazilmis bir cevirme; degilse nil.
    public static func convert(_ text: String) -> Conversion? {
        for candidate in readings(text) {
            guard let from = find(candidate.from), let to = find(candidate.to), from.kind == to.kind else { continue }
            return Conversion(value: convert(candidate.amount, from: from, to: to), from: from, to: to)
        }
        return nil
    }

    public static func convert(_ amount: Double, from: UnitInfo, to: UnitInfo) -> Double {
        (amount * from.factor + from.offset - to.offset) / to.factor
    }

    /// Baslatici icin sonuc: alti anlamli basamak, gecerli dilde.
    public static func format(_ value: Double, locale: Locale = .current) -> String {
        if value == 0 { return "0" }
        let magnitude = floor(log10(abs(value)))
        let formatter = NumberFormatter()
        formatter.locale = locale
        if magnitude >= 15 || magnitude < -6 {
            formatter.numberStyle = .scientific
            formatter.maximumSignificantDigits = 6
            return formatter.string(from: NSNumber(value: value)) ?? String(value)
        }
        let decimals = Int(min(max(5 - magnitude, 0), 10))
        formatter.numberStyle = .decimal
        formatter.maximumFractionDigits = max(decimals, 1)
        formatter.roundingMode = .halfUp
        let factor = pow(10, Double(decimals))
        return formatter.string(from: NSNumber(value: (value * factor).rounded() / factor)) ?? String(value)
    }

    private static func normalize(_ name: String) -> String {
        name.trimmingCharacters(in: .whitespaces).lowercased().split(separator: " ").joined(separator: " ")
    }

    private static let units: [String: UnitInfo] = {
        var units: [String: UnitInfo] = [:]
        func add(_ symbol: String, _ kind: UnitKind, _ factor: Double, _ offset: Double = 0, _ names: String...) {
            let unit = UnitInfo(symbol: symbol, kind: kind, factor: factor, offset: offset)
            units[LauncherUnits.normalize(symbol)] = unit
            for name in names { units[LauncherUnits.normalize(name)] = unit }
        }
        // Uzunluk (metre)
        add("mm", .length, 0.001, 0, "millimeter", "millimeters", "millimetre", "millimetres", "milimetre", "milímetro", "milímetros", "milimetro", "milimetros")
        add("cm", .length, 0.01, 0, "centimeter", "centimeters", "centimetre", "centimetres", "santimetre", "santim", "zentimeter", "centímetro", "centímetros", "centimetro", "centimetros")
        add("m", .length, 1, 0, "meter", "meters", "metre", "metres", "metro", "metros")
        add("km", .length, 1000, 0, "kilometer", "kilometers", "kilometre", "kilometres", "kilómetro", "kilómetros", "kilometro", "kilometros")
        add("in", .length, 0.0254, 0, "inch", "inches", "\"", "inç", "zoll", "pulgada", "pulgadas")
        add("ft", .length, 0.3048, 0, "foot", "feet", "'", "fit", "ayak", "fuß", "fuss", "pie", "pies")
        add("yd", .length, 0.9144, 0, "yard", "yards", "yarda", "yardas")
        add("mi", .length, 1609.344, 0, "mile", "miles", "mil", "meile", "meilen", "milla", "millas")
        add("nmi", .length, 1852, 0, "nautical mile", "nautical miles", "deniz mili", "seemeile", "seemeilen", "milla náutica", "millas náuticas")
        // Agirlik (kilogram)
        add("mg", .weight, 1e-6, 0, "milligram", "milligrams", "miligram", "milligramm", "miligramo", "miligramos")
        add("g", .weight, 0.001, 0, "gram", "grams", "gramme", "grammes", "gramm", "gramo", "gramos")
        add("kg", .weight, 1, 0, "kilogram", "kilograms", "kilo", "kilos", "kilogramm", "kilogramo", "kilogramos")
        add("t", .weight, 1000, 0, "ton", "tons", "tonne", "tonnes", "tonnen", "tonelada", "toneladas")
        add("oz", .weight, 0.028349523125, 0, "ounce", "ounces", "ons", "unze", "unzen", "onza", "onzas")
        add("lb", .weight, 0.45359237, 0, "lbs", "pound", "pounds", "libre", "pfund", "libra", "libras")
        add("st", .weight, 6.35029318, 0, "stone", "stones")
        // Sicaklik (santigrat)
        add("°C", .temperature, 1, 0, "c", "celsius", "santigrat", "santigrad", "grad celsius", "grados celsius")
        add("°F", .temperature, 5.0 / 9, -160.0 / 9, "f", "fahrenheit")
        add("K", .temperature, 1, -273.15, "kelvin")
        // Hacim (litre)
        add("ml", .volume, 0.001, 0, "milliliter", "milliliters", "millilitre", "millilitres", "mililitre", "mililitro", "mililitros")
        add("cl", .volume, 0.01, 0, "centiliter", "centiliters", "centilitre", "santilitre", "zentiliter", "centilitro", "centilitros")
        add("dl", .volume, 0.1, 0, "deciliter", "decilitre", "desilitre", "deziliter", "decilitro", "decilitros")
        add("l", .volume, 1, 0, "liter", "liters", "litre", "litres", "litro", "litros")
        add("m³", .volume, 1000, 0, "m3", "cubic meter", "cubic meters", "cubic metre", "metreküp", "kubikmeter", "metro cúbico", "metros cúbicos")
        add("gal", .volume, 3.785411784, 0, "gallon", "gallons", "galon", "gallone", "gallonen", "galón", "galones")
        add("qt", .volume, 0.946352946, 0, "quart", "quarts")
        add("pt", .volume, 0.473176473, 0, "pint", "pints", "pinta", "pintas")
        add("cup", .volume, 0.2365882365, 0, "cups", "taza", "tazas")
        add("fl oz", .volume, 0.0295735295625, 0, "floz", "fluid ounce", "fluid ounces")
        // Hiz (metre/saniye)
        add("m/s", .speed, 1, 0, "mps", "meters per second", "metres per second")
        add("km/h", .speed, 1 / 3.6, 0, "kmh", "kph", "km/sa", "kilometers per hour", "kilometres per hour")
        add("mph", .speed, 0.44704, 0, "mi/h", "miles per hour", "mil/sa")
        add("kn", .speed, 1852 / 3600.0, 0, "kt", "knot", "knots", "knoten", "nudo", "nudos", "knot/sa")
        add("ft/s", .speed, 0.3048, 0, "fps")
        // Veri (bayt; kB, MB... binlik, KiB, MiB... 1024'luk)
        add("bit", .data, 0.125, 0, "bits")
        add("B", .data, 1, 0, "byte", "bytes", "bayt")
        add("kB", .data, 1e3, 0, "kilobyte", "kilobytes", "kilobayt")
        add("MB", .data, 1e6, 0, "megabyte", "megabytes", "megabayt")
        add("GB", .data, 1e9, 0, "gigabyte", "gigabytes", "gigabayt")
        add("TB", .data, 1e12, 0, "terabyte", "terabytes", "terabayt")
        add("PB", .data, 1e15, 0, "petabyte", "petabytes", "petabayt")
        add("KiB", .data, 1024, 0, "kibibyte", "kibibytes")
        add("MiB", .data, 1024.0 * 1024, 0, "mebibyte", "mebibytes")
        add("GiB", .data, 1024.0 * 1024 * 1024, 0, "gibibyte", "gibibytes")
        add("TiB", .data, 1024.0 * 1024 * 1024 * 1024, 0, "tebibyte", "tebibytes")
        add("kbit", .data, 1e3 / 8, 0, "kilobit", "kilobits", "kb/s", "kbps")
        add("Mbit", .data, 1e6 / 8, 0, "megabit", "megabits", "mbps")
        add("Gbit", .data, 1e9 / 8, 0, "gigabit", "gigabits", "gbps")
        return units
    }()
}

/// Baslaticida asistana soru: "? dock'u sola al". Windows karsiligi: Dock/LauncherSources.cs AssistantSource.
public enum LauncherAssistant {
    public static let prefix: Character = "?"

    /// Metin ? ile basliyorsa sorunun kendisi (bos olabilir); degilse nil.
    public static func question(_ query: String) -> String? {
        guard query.first == prefix else { return nil }
        return String(query.dropFirst()).trimmingCharacters(in: .whitespaces)
    }
}
