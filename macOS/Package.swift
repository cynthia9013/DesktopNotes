// swift-tools-version: 5.9
import PackageDescription

let package = Package(
    name: "DesktopNotesMac",
    platforms: [.macOS(.v13)],
    products: [.executable(name: "DesktopNotesMac", targets: ["DesktopNotesMac"])],
    targets: [
        .target(name: "NotesCore"),
        .executableTarget(name: "DesktopNotesMac", dependencies: ["NotesCore"]),
        .testTarget(name: "NotesCoreTests", dependencies: ["NotesCore"])
    ]
)
