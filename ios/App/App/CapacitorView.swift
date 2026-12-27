import Foundation
import SwiftUI
import Capacitor

/// Resolves Next.js static-export extensionless routes (e.g. `/sort` -> `<basePath>/sort.html`,
/// `/brisbane/moorooka` -> `<basePath>/brisbane/moorooka.html`) before falling back to `index.html`.
public struct GoodSortStaticHtmlRouter: Router {
    public var basePath: String = ""

    public init() {}

    public func route(for path: String) -> String {
        let normalizedBase = basePath.hasSuffix("/") ? String(basePath.dropLast()) : basePath
        let fileManager = FileManager.default
        let segments = path.split(separator: "/")
        if segments.contains("..") {
            return normalizedBase + "/index.html"
        }

        let trimmed = path.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        if trimmed.isEmpty {
            return normalizedBase + "/index.html"
        }

        let relativePath = "/" + trimmed
        let pathUrl = URL(fileURLWithPath: relativePath)

        if !pathUrl.pathExtension.isEmpty {
            return normalizedBase + relativePath
        }

        let htmlCandidate = normalizedBase + relativePath + ".html"
        var isDir: ObjCBool = false
        if fileManager.fileExists(atPath: htmlCandidate, isDirectory: &isDir), !isDir.boolValue {
            return htmlCandidate
        }

        let dirIndexCandidate = normalizedBase + relativePath + "/index.html"
        isDir = false
        if fileManager.fileExists(atPath: dirIndexCandidate, isDirectory: &isDir), !isDir.boolValue {
            return dirIndexCandidate
        }

        let directCandidate = normalizedBase + relativePath
        isDir = false
        if fileManager.fileExists(atPath: directCandidate, isDirectory: &isDir), !isDir.boolValue {
            return directCandidate
        }

        return normalizedBase + "/index.html"
    }
}

public final class GoodSortBridgeViewController: CAPBridgeViewController {
    override public func router() -> Router {
        GoodSortStaticHtmlRouter()
    }
}

public struct CapacitorView: UIViewControllerRepresentable {
    public func makeUIViewController(context: Context) -> CAPBridgeViewController {
        GoodSortBridgeViewController()
    }

    public func updateUIViewController(_ vc: CAPBridgeViewController, context: Context) {}
}
