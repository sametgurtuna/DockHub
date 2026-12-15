import Foundation
#if canImport(FoundationXML)
import FoundationXML
#endif

// RSS 2.0, RSS 1.0 (RDF) ve Atom akislari; bir web sayfasinin akisini bulma.
// Windows karsiligi: src/CustomDock/Core/FeedParser.cs. Ayni kurallar, ayni test vakalari.

public struct FeedItem: Sendable, Equatable {
    public let title: String
    public let link: String
    public let published: Date?
    public let source: String
    public let summary: String?

    public init(title: String, link: String, published: Date?, source: String, summary: String?) {
        self.title = title
        self.link = link
        self.published = published
        self.source = source
        self.summary = summary
    }
}

public struct FeedSuggestion: Sendable, Equatable {
    public let name: String
    public let url: String
    public let topic: String
    public let language: String
}

public enum FeedParser {
    static let atom = "http://www.w3.org/2005/Atom"
    static let rss1 = "http://purl.org/rss/1.0/"
    static let dc = "http://purl.org/dc/elements/1.1/"
    static let content = "http://purl.org/rss/1.0/modules/content/"

    // MARK: - Kodlama

    /// Indirilen akisi metne cevirir. Bircok Turk sitesi akisini ISO-8859-9 ya da windows-1254 verir ve bunu yalniz XML
    /// bildiriminde soyler; UTF-8 diye okumak "g, s, i" harflerini bozar. Sira: bayt sirasi isareti, XML bildirimi,
    /// basligin charset'i; hicbiri yoksa baytlar gecerli UTF-8 ise UTF-8, degilse Turk sitesi icin windows-1254
    /// (digerleri icin windows-1252).
    public static func decode(_ data: Data, headerCharset: String?, host: String? = nil) -> String {
        let bytes = [UInt8](data)
        if let (text, _) = bomDecode(bytes) { return text }
        if let name = declaredEncoding(bytes), let text = decode(bytes, named: name) { return text }
        if let name = headerCharset, let text = decode(bytes, named: name) { return text }
        if let text = String(validatingUTF8Bytes: bytes) { return text }
        let turkish = host?.lowercased().hasSuffix(".tr") == true
        return singleByte(bytes, table: turkish ? .windows1254 : .windows1252)
    }

    private static func bomDecode(_ bytes: [UInt8]) -> (String, Int)? {
        if bytes.count >= 3, bytes[0] == 0xEF, bytes[1] == 0xBB, bytes[2] == 0xBF {
            return (String(decoding: bytes[3...], as: UTF8.self), 3)
        }
        if bytes.count >= 2, bytes[0] == 0xFF, bytes[1] == 0xFE {
            return (String(data: Data(bytes[2...]), encoding: .utf16LittleEndian) ?? "", 2)
        }
        if bytes.count >= 2, bytes[0] == 0xFE, bytes[1] == 0xFF {
            return (String(data: Data(bytes[2...]), encoding: .utf16BigEndian) ?? "", 2)
        }
        return nil
    }

    /// <?xml ... encoding="..."?> icindeki ad.
    private static func declaredEncoding(_ bytes: [UInt8]) -> String? {
        let head = String(decoding: bytes.prefix(256).map { $0 < 128 ? $0 : 63 }, as: UTF8.self)
        return firstGroup(#"^\s*<\?xml[^>]*?\bencoding\s*=\s*["']([A-Za-z0-9._:-]+)["']"#, in: head)
    }

    enum SingleByteTable { case latin1, latin9Turkish, windows1252, windows1254 }

    private static func decode(_ bytes: [UInt8], named raw: String) -> String? {
        let name = raw.trimmingCharacters(in: .whitespaces).trimmingCharacters(in: CharacterSet(charactersIn: "\"'")).lowercased()
        switch name {
        case "": return nil
        case "utf-8", "utf8", "unicode-1-1-utf-8": return String(decoding: bytes, as: UTF8.self)
        case "us-ascii", "ascii": return singleByte(bytes, table: .windows1252)
        case "iso-8859-1", "iso8859-1", "latin1", "l1", "iso_8859-1": return singleByte(bytes, table: .latin1)
        case "windows-1252", "cp1252", "x-cp1252": return singleByte(bytes, table: .windows1252)
        case "iso-8859-9", "iso8859-9", "latin5", "l5", "iso_8859-9": return singleByte(bytes, table: .latin9Turkish)
        case "windows-1254", "cp1254", "x-cp1254": return singleByte(bytes, table: .windows1254)
        case "utf-16le": return String(data: Data(bytes), encoding: .utf16LittleEndian)
        case "utf-16be": return String(data: Data(bytes), encoding: .utf16BigEndian)
        case "utf-16", "unicode": return String(data: Data(bytes), encoding: .utf16)
        default:
            #if canImport(Darwin)
            let cf = CFStringConvertIANACharSetNameToEncoding(name as CFString)
            guard cf != kCFStringEncodingInvalidId else { return nil }
            return String(data: Data(bytes), encoding: String.Encoding(rawValue: CFStringConvertEncodingToNSStringEncoding(cf)))
            #else
            return nil
            #endif
        }
    }

    private static let cp1252High: [UInt32] = [
        0x20AC, 0x81, 0x201A, 0x0192, 0x201E, 0x2026, 0x2020, 0x2021, 0x02C6, 0x2030, 0x0160, 0x2039, 0x0152, 0x8D, 0x017D, 0x8F,
        0x90, 0x2018, 0x2019, 0x201C, 0x201D, 0x2022, 0x2013, 0x2014, 0x02DC, 0x2122, 0x0161, 0x203A, 0x0153, 0x9D, 0x017E, 0x0178,
    ]

    /// Latin-1 ile ISO-8859-9 (ve 1252 ile 1254) arasindaki tek fark bu alti Turk harfidir.
    private static let turkishLetters: [UInt8: UInt32] = [0xD0: 0x011E, 0xDD: 0x0130, 0xDE: 0x015E, 0xF0: 0x011F, 0xFD: 0x0131, 0xFE: 0x015F]

    static func singleByte(_ bytes: [UInt8], table: SingleByteTable) -> String {
        var scalars = String.UnicodeScalarView()
        for b in bytes {
            var value = UInt32(b)
            if b >= 0x80 && b <= 0x9F && (table == .windows1252 || table == .windows1254) {
                value = cp1252High[Int(b - 0x80)]
                if table == .windows1254 && (b == 0x8E || b == 0x9E) { value = UInt32(b) }
            }
            if table == .latin9Turkish || table == .windows1254, let letter = turkishLetters[b] { value = letter }
            scalars.append(Unicode.Scalar(value) ?? "?")
        }
        return String(scalars)
    }

    // MARK: - Okuma

    /// Akisin basligi ve ogeleri, en yeni once; metin bir akis degilse nil.
    public static func parse(_ xml: String, fallbackTitle: String? = nil) -> (title: String, items: [FeedItem])? {
        guard let root = XMLTree.parse(xml) else { return nil }
        var title: String
        var items: [FeedItem] = []
        var pending: [(String?, String?, Date?, String?)] = []

        if root.namespace == atom && root.name == "feed" {
            title = root.child(atom, "title")?.text ?? fallbackTitle ?? ""
            for entry in root.children(atom, "entry") {
                let links = entry.children(atom, "link")
                let link = links.first { ["", "alternate"].contains($0.attributes["rel"] ?? "") } ?? links.first
                pending.append((entry.child(atom, "title")?.text, link?.attributes["href"],
                                date(entry.child(atom, "published")?.text ?? entry.child(atom, "updated")?.text),
                                entry.child(atom, "summary")?.text ?? entry.child(atom, "content")?.text))
            }
        } else if root.name == "rss" {
            guard let channel = root.child("", "channel") else { return nil }
            title = channel.child("", "title")?.text ?? fallbackTitle ?? ""
            for item in channel.children("", "item") {
                pending.append((item.child("", "title")?.text, item.child("", "link")?.text ?? item.child("", "guid")?.text,
                                date(item.child("", "pubDate")?.text ?? item.child(dc, "date")?.text),
                                item.child("", "description")?.text ?? item.child(content, "encoded")?.text))
            }
        } else if root.name == "RDF" {
            title = root.child(rss1, "channel")?.child(rss1, "title")?.text ?? fallbackTitle ?? ""
            for item in root.children(rss1, "item") {
                pending.append((item.child(rss1, "title")?.text, item.child(rss1, "link")?.text,
                                date(item.child(dc, "date")?.text), item.child(rss1, "description")?.text))
            }
        } else {
            return nil
        }

        title = clean(title) ?? ""
        for (itemTitle, link, published, summary) in pending {
            guard let itemTitle = clean(itemTitle), !itemTitle.isEmpty,
                  let link = link?.trimmingCharacters(in: .whitespacesAndNewlines), !link.isEmpty,
                  let url = URL(string: link), ["http", "https"].contains(url.scheme?.lowercased() ?? ""), url.host != nil else { continue }
            var text = clean(summary)
            if let t = text, t.count > 240 {
                text = String(t.prefix(239)).trimmingCharacters(in: .whitespaces) + "…"
            }
            items.append(FeedItem(title: itemTitle, link: url.absoluteString, published: published, source: title,
                                  summary: text?.isEmpty == false ? text : nil))
        }
        return (title, newestFirst(items))
    }

    private static func newestFirst(_ items: [FeedItem]) -> [FeedItem] {
        items.enumerated().sorted { a, b in
            let x = a.element.published ?? .distantPast, y = b.element.published ?? .distantPast
            return x != y ? x > y : a.offset < b.offset
        }.map(\.element)
    }

    /// Duz metin: etiketler yok, varliklar cozulmus, bosluklar tek.
    public static func clean(_ text: String?) -> String? {
        guard let text else { return nil }
        let plain = htmlDecode(replace(#"<[^>]*>"#, in: text, with: " "))
        return replace(#"\s+"#, in: plain, with: " ").trimmingCharacters(in: .whitespacesAndNewlines)
    }

    private static let entities: [String: String] = [
        "amp": "&", "lt": "<", "gt": ">", "quot": "\"", "apos": "'", "nbsp": "\u{00A0}", "ndash": "–", "mdash": "—",
        "lsquo": "‘", "rsquo": "’", "sbquo": "‚", "ldquo": "“", "rdquo": "”", "bdquo": "„", "hellip": "…", "copy": "©",
        "reg": "®", "trade": "™", "euro": "€", "pound": "£", "yen": "¥", "laquo": "«", "raquo": "»", "bull": "•",
        "middot": "·", "deg": "°", "times": "×", "divide": "÷", "shy": "\u{00AD}", "iexcl": "¡", "iquest": "¿",
        "auml": "ä", "ouml": "ö", "uuml": "ü", "Auml": "Ä", "Ouml": "Ö", "Uuml": "Ü", "szlig": "ß", "ccedil": "ç",
        "Ccedil": "Ç", "eacute": "é", "egrave": "è", "ecirc": "ê", "aacute": "á", "agrave": "à", "acirc": "â",
        "iacute": "í", "oacute": "ó", "uacute": "ú", "ntilde": "ñ", "Ntilde": "Ñ", "Eacute": "É", "Aacute": "Á",
        "Iacute": "Í", "Oacute": "Ó", "Uacute": "Ú", "icirc": "î", "ocirc": "ô", "ucirc": "û",
    ]

    /// HTML varliklari: &amp; &#39; &#x2019; ve yaygin adlilar.
    public static func htmlDecode(_ text: String) -> String {
        guard text.contains("&") else { return text }
        var result = ""
        var rest = Substring(text)
        while let amp = rest.firstIndex(of: "&") {
            result += rest[..<amp]
            let after = rest[rest.index(after: amp)...]
            if let semi = after.prefix(12).firstIndex(of: ";") {
                let name = String(after[..<semi])
                var decoded: String?
                if name.hasPrefix("#x") || name.hasPrefix("#X") {
                    decoded = UInt32(name.dropFirst(2), radix: 16).flatMap(Unicode.Scalar.init).map { String($0) }
                } else if name.hasPrefix("#") {
                    decoded = UInt32(name.dropFirst()).flatMap(Unicode.Scalar.init).map { String($0) }
                } else {
                    decoded = entities[name]
                }
                if let decoded {
                    result += decoded
                    rest = after[after.index(after: semi)...]
                    continue
                }
            }
            result += "&"
            rest = after
        }
        return result + rest
    }

    /// RSS'in RFC 822 tarihleri ("Sat, 12 Dec 2026 15:04:05 +0300", "GMT", "EST") ve Atom'un ISO 8601 tarihleri.
    public static func date(_ raw: String?) -> Date? {
        guard let raw else { return nil }
        let text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        if text.isEmpty { return nil }
        if !text.contains(","), let iso = DateText.iso(text) { return iso }
        var value = replace(#"^\s*[A-Za-z]{3,9},\s*"#, in: text, with: "")
        var offset = 0
        if let match = firstMatch(#"\s([A-Z]{1,4}|[+-]\d{4})\s*$"#, in: value) {
            let zone = match.group
            switch zone {
            case "GMT", "UT", "UTC", "Z": offset = 0
            case "EST": offset = -5 * 3600
            case "EDT": offset = -4 * 3600
            case "CST": offset = -6 * 3600
            case "CDT": offset = -5 * 3600
            case "MST": offset = -7 * 3600
            case "MDT": offset = -6 * 3600
            case "PST": offset = -8 * 3600
            case "PDT": offset = -7 * 3600
            default:
                if zone.count == 5, let h = Int(zone.dropFirst().prefix(2)), let m = Int(zone.suffix(2)) {
                    offset = (zone.hasPrefix("-") ? -1 : 1) * (h * 3600 + m * 60)
                }
            }
            value = String(value[..<match.start]).trimmingCharacters(in: .whitespaces)
        }
        let formatter = DateFormatter()
        formatter.locale = Locale(identifier: "en_US_POSIX")
        formatter.timeZone = TimeZone(secondsFromGMT: 0)
        for format in ["d MMM yyyy HH:mm:ss", "d MMM yyyy HH:mm", "d MMM yy HH:mm:ss", "d MMMM yyyy HH:mm:ss"] {
            formatter.dateFormat = format
            if let local = formatter.date(from: value) { return local.addingTimeInterval(TimeInterval(-offset)) }
        }
        return DateText.iso(text)
    }

    // MARK: - Sayfadan akis bulma

    /// Bir web sayfasinin duyurdugu akislar (<link rel="alternate" type="application/rss+xml">), mutlak adresle.
    public static func discover(_ html: String, page: URL) -> [String] {
        var found: [String] = []
        for tag in matches(#"<link\b[^>]*>"#, in: html, caseInsensitive: true) {
            guard let href = attribute(tag, "href"), let rel = attribute(tag, "rel"),
                  rel.range(of: "alternate", options: .caseInsensitive) != nil,
                  let type = attribute(tag, "type"),
                  type.range(of: "rss", options: .caseInsensitive) != nil || type.range(of: "atom", options: .caseInsensitive) != nil,
                  let absolute = URL(string: htmlDecode(href), relativeTo: page)?.absoluteURL,
                  ["http", "https"].contains(absolute.scheme?.lowercased() ?? "") else { continue }
            if !found.contains(absolute.absoluteString) { found.append(absolute.absoluteString) }
        }
        return found
    }

    private static func attribute(_ tag: String, _ name: String) -> String? {
        let pattern = #"\b"# + name + #"\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s>]+))"#
        guard let regex = try? NSRegularExpression(pattern: pattern, options: .caseInsensitive),
              let m = regex.firstMatch(in: tag, range: NSRange(tag.startIndex..., in: tag)) else { return nil }
        for group in 1...3 {
            if let r = Range(m.range(at: group), in: tag) { return String(tag[r]) }
        }
        return nil
    }

    /// Metin bir web sayfasina degil de akisa mi benziyor.
    public static func looksLikeFeed(_ text: String) -> Bool {
        let head = text.prefix(600)
        return ["<rss", "<feed", "<rdf:RDF"].contains { head.range(of: $0, options: .caseInsensitive) != nil }
    }

    // MARK: - Oneriler ve birlestirme

    /// Baslangic icin akislar, dile gore; Ingilizce olanlar her dilde sunulur.
    public static let suggestions: [FeedSuggestion] = [
        .init(name: "The Verge", url: "https://www.theverge.com/rss/index.xml", topic: "Technology", language: "en"),
        .init(name: "Ars Technica", url: "https://feeds.arstechnica.com/arstechnica/index", topic: "Technology", language: "en"),
        .init(name: "ScienceDaily", url: "https://www.sciencedaily.com/rss/all.xml", topic: "Science", language: "en"),
        .init(name: "Phys.org", url: "https://phys.org/rss-feed/", topic: "Science", language: "en"),
        .init(name: "BBC News", url: "https://feeds.bbci.co.uk/news/rss.xml", topic: "News", language: "en"),
        .init(name: "NPR", url: "https://feeds.npr.org/1001/rss.xml", topic: "News", language: "en"),
        .init(name: "Polygon", url: "https://www.polygon.com/rss/index.xml", topic: "Games", language: "en"),
        .init(name: "PC Gamer", url: "https://www.pcgamer.com/rss/", topic: "Games", language: "en"),
        .init(name: "Webtekno", url: "https://www.webtekno.com/rss.xml", topic: "Technology", language: "tr"),
        .init(name: "ShiftDelete.Net", url: "https://shiftdelete.net/feed", topic: "Technology", language: "tr"),
        .init(name: "BBC Türkçe", url: "https://feeds.bbci.co.uk/turkce/rss.xml", topic: "News", language: "tr"),
        .init(name: "NTV Gündem", url: "https://www.ntv.com.tr/gundem.rss", topic: "News", language: "tr"),
        .init(name: "heise online", url: "https://www.heise.de/rss/heise-atom.xml", topic: "Technology", language: "de"),
        .init(name: "Golem.de", url: "https://rss.golem.de/rss.php?feed=RSS2.0", topic: "Technology", language: "de"),
        .init(name: "tagesschau", url: "https://www.tagesschau.de/xml/rss2", topic: "News", language: "de"),
        .init(name: "Xataka", url: "https://www.xataka.com/feedburner.xml", topic: "Technology", language: "es"),
        .init(name: "BBC Mundo", url: "https://feeds.bbci.co.uk/mundo/rss.xml", topic: "News", language: "es"),
        .init(name: "El País", url: "https://feeds.elpais.com/mrss-s/pages/ep/site/elpais.com/portada", topic: "News", language: "es"),
    ]

    /// Bir dilin onerileri: once kendi dilindekiler, sonra Ingilizceler.
    public static func suggestions(for language: String) -> [FeedSuggestion] {
        suggestions.filter { $0.language == language } + (language == "en" ? [] : suggestions.filter { $0.language == "en" })
    }

    /// Birkac akisin ogeleri birlikte, en yeni once, ayni baglanti iki kez olmadan.
    public static func merge(_ feeds: [[FeedItem]], count: Int) -> [FeedItem] {
        var seen = Set<String>()
        var unique: [FeedItem] = []
        for item in feeds.joined() where seen.insert(item.link.lowercased()).inserted {
            unique.append(item)
        }
        return Array(newestFirst(unique).prefix(count))
    }

    // MARK: - Regex yardimcilari

    private static func replace(_ pattern: String, in text: String, with template: String) -> String {
        guard let regex = try? NSRegularExpression(pattern: pattern) else { return text }
        return regex.stringByReplacingMatches(in: text, range: NSRange(text.startIndex..., in: text), withTemplate: template)
    }

    private static func firstGroup(_ pattern: String, in text: String) -> String? {
        firstMatch(pattern, in: text)?.group
    }

    private static func firstMatch(_ pattern: String, in text: String) -> (start: String.Index, group: String)? {
        guard let regex = try? NSRegularExpression(pattern: pattern),
              let m = regex.firstMatch(in: text, range: NSRange(text.startIndex..., in: text)),
              let whole = Range(m.range, in: text), let group = Range(m.range(at: 1), in: text) else { return nil }
        return (whole.lowerBound, String(text[group]))
    }

    private static func matches(_ pattern: String, in text: String, caseInsensitive: Bool) -> [String] {
        guard let regex = try? NSRegularExpression(pattern: pattern, options: caseInsensitive ? [.caseInsensitive] : []) else { return [] }
        return regex.matches(in: text, range: NSRange(text.startIndex..., in: text)).compactMap { Range($0.range, in: text).map { String(text[$0]) } }
    }
}

extension String {
    /// Baytlar gecerli UTF-8 ise metin, degilse nil.
    init?(validatingUTF8Bytes bytes: [UInt8]) {
        var iterator = bytes.makeIterator()
        var decoder = UTF8()
        var scalars = String.UnicodeScalarView()
        loop: while true {
            switch decoder.decode(&iterator) {
            case .scalarValue(let s): scalars.append(s)
            case .emptyInput: break loop
            case .error: return nil
            }
        }
        self = String(scalars)
    }
}

/// XMLParser ile kurulan kucuk bir agac (yalniz akis okumak icin).
final class XMLTree: NSObject, XMLParserDelegate {
    final class Node {
        let namespace: String
        let name: String
        let attributes: [String: String]
        var nodes: [Node] = []
        var text = ""

        init(namespace: String, name: String, attributes: [String: String]) {
            self.namespace = namespace
            self.name = name
            self.attributes = attributes
        }

        func child(_ namespace: String, _ name: String) -> Node? { nodes.first { $0.namespace == namespace && $0.name == name } }
        func children(_ namespace: String, _ name: String) -> [Node] { nodes.filter { $0.namespace == namespace && $0.name == name } }
    }

    private var stack: [Node] = []
    private var root: Node?

    /// Kok dugum; metin XML degilse nil. XML bildirimindeki kodlama yok sayilir (metin zaten cozulmus).
    static func parse(_ xml: String) -> Node? {
        var text = xml.trimmingCharacters(in: .whitespacesAndNewlines)
        if let regex = try? NSRegularExpression(pattern: #"^(<\?xml[^>]*?\bencoding\s*=\s*["'])[^"']*(["'])"#) {
            text = regex.stringByReplacingMatches(in: text, range: NSRange(text.startIndex..., in: text), withTemplate: "$1UTF-8$2")
        }
        let parser = XMLParser(data: Data(text.utf8))
        parser.shouldProcessNamespaces = true
        parser.shouldResolveExternalEntities = false
        let tree = XMLTree()
        parser.delegate = tree
        guard parser.parse(), let root = tree.root else { return nil }
        return root
    }

    func parser(_ parser: XMLParser, didStartElement elementName: String, namespaceURI: String?, qualifiedName: String?,
                attributes: [String: String] = [:]) {
        let node = Node(namespace: namespaceURI ?? "", name: elementName, attributes: attributes)
        if let parent = stack.last { parent.nodes.append(node) } else if root == nil { root = node }
        stack.append(node)
    }

    func parser(_ parser: XMLParser, didEndElement elementName: String, namespaceURI: String?, qualifiedName: String?) {
        stack.removeLast()
    }

    func parser(_ parser: XMLParser, foundCharacters string: String) {
        // .NET XElement.Value gibi: alt dugumlerin metni de dahil.
        for node in stack { node.text += string }
    }

    func parser(_ parser: XMLParser, foundCDATA CDATABlock: Data) {
        let string = String(decoding: CDATABlock, as: UTF8.self)
        for node in stack { node.text += string }
    }
}
