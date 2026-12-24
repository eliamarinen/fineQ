import Foundation
import SwiftUI

/// A selectable display language for the fineQ UI.
struct AppLanguage: Identifiable, Hashable {
    let code: String
    let nativeName: String
    var isRightToLeft: Bool = false
    var id: String { code }
}

/// JSON-backed runtime localization service using shared `Locales/*.json` resources.
@MainActor
final class LocalizationService: ObservableObject {
    static let autoCode = "auto"
    static let shared = LocalizationService()

    static let supportedLanguages: [AppLanguage] = [
        AppLanguage(code: autoCode, nativeName: "System default"),
        AppLanguage(code: "en", nativeName: "English"),
        AppLanguage(code: "hu", nativeName: "Magyar (Hungarian)"),
        AppLanguage(code: "zh", nativeName: "简体中文 (Chinese)"),
        AppLanguage(code: "es", nativeName: "Español (Spanish)"),
        AppLanguage(code: "fr", nativeName: "Français (French)"),
        AppLanguage(code: "de", nativeName: "Deutsch (German)"),
        AppLanguage(code: "pt", nativeName: "Português (Portuguese)"),
        AppLanguage(code: "ru", nativeName: "Русский (Russian)"),
        AppLanguage(code: "ja", nativeName: "日本語 (Japanese)"),
        AppLanguage(code: "ko", nativeName: "한국어 (Korean)"),
        AppLanguage(code: "ar", nativeName: "العربية (Arabic)", isRightToLeft: true),
        AppLanguage(code: "hi", nativeName: "हिन्दी (Hindi)")
    ]

    private static let availableCodes: Set<String> = [
        "en", "hu", "zh", "es", "fr", "de", "pt", "ru", "ja", "ko", "ar", "hi"
    ]
    private static let defaultsKey = "fineq.uiLanguage"

    @Published private(set) var selectedCode: String
    @Published private(set) var effectiveCode: String

    private var english: [String: String] = [:]
    private var active: [String: String] = [:]

    var isRightToLeft: Bool {
        effectiveCode == "ar"
    }

    private init() {
        self.selectedCode = Self.autoCode
        self.effectiveCode = "en"
        self.english = Self.loadFile(code: "en")
        let saved = UserDefaults.standard.string(forKey: Self.defaultsKey) ?? Self.autoCode
        self.selectedCode = (saved == Self.autoCode || Self.availableCodes.contains(saved)) ? saved : Self.autoCode
        apply(code: self.selectedCode)
    }

    func setLanguage(_ code: String) {
        let normalized = code.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
        let valid = (normalized == Self.autoCode || Self.availableCodes.contains(normalized)) ? normalized : Self.autoCode
        selectedCode = valid
        UserDefaults.standard.set(valid, forKey: Self.defaultsKey)
        apply(code: valid)
    }

    func translate(_ key: String) -> String {
        if let value = active[key], !value.isEmpty {
            return value
        }
        if let fallback = english[key], !fallback.isEmpty {
            return fallback
        }
        return key
    }

    func format(_ key: String, _ args: String...) -> String {
        var result = translate(key)
        for (index, arg) in args.enumerated() {
            result = result.replacingOccurrences(of: "{\(index)}", with: arg)
        }
        return result
    }

    func displayName(for language: AppLanguage) -> String {
        language.code == Self.autoCode ? translate("lang.auto") : language.nativeName
    }

    private func apply(code: String) {
        let resolved = Self.resolveEffectiveCode(code)
        effectiveCode = resolved
        if resolved == "en" {
            active = english
        } else {
            let loaded = Self.loadFile(code: resolved)
            active = loaded.isEmpty ? english : loaded
        }
    }

    private static func resolveEffectiveCode(_ code: String) -> String {
        if code != autoCode && availableCodes.contains(code) {
            return code
        }
        for preferred in Locale.preferredLanguages {
            let prefix = String(preferred.prefix(2)).lowercased()
            if availableCodes.contains(prefix) {
                return prefix
            }
        }
        return "en"
    }

    private static func loadFile(code: String) -> [String: String] {
        guard let url = Bundle.main.url(forResource: code, withExtension: "json", subdirectory: "Locales")
                ?? Bundle.main.url(forResource: code, withExtension: "json") else {
            return [:]
        }
        guard let data = try? Data(contentsOf: url),
              let object = try? JSONSerialization.jsonObject(with: data) as? [String: String] else {
            return [:]
        }
        return object
    }
}

/// Short static accessor for localized strings on macOS.
@MainActor
enum L {
    static func t(_ key: String) -> String {
        LocalizationService.shared.translate(key)
    }

    static func f(_ key: String, _ args: String...) -> String {
        var result = LocalizationService.shared.translate(key)
        for (index, arg) in args.enumerated() {
            result = result.replacingOccurrences(of: "{\(index)}", with: arg)
        }
        return result
    }
}
