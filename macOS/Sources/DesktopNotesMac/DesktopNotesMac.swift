import AppKit
import SwiftUI
import NotesCore

@MainActor
final class NoteStore: ObservableObject {
    @Published private(set) var document = NoteDocument()
    @Published var message: String?
    private let path = URL.applicationSupportDirectory
        .appendingPathComponent("DesktopNotesMac").appendingPathComponent("notes.json")
    private var loadFailed = false

    init() {
        guard FileManager.default.fileExists(atPath: path.path) else { return }
        do {
            document = try JSONDecoder().decode(NoteDocument.self, from: Data(contentsOf: path))
        } catch {
            loadFailed = true
            message = "现有便笺无法读取。原始文件仍保存在应用数据目录。"
        }
    }

    func update(_ edit: (inout NoteDocument) -> Void) {
        guard !loadFailed else { message = "请先恢复可读取的便笺数据。"; return }
        var next = document
        edit(&next)
        do {
            try FileManager.default.createDirectory(at: path.deletingLastPathComponent(), withIntermediateDirectories: true)
            try JSONEncoder().encode(next).write(to: path, options: .atomic)
            document = next
        } catch {
            message = "保存失败。请检查磁盘空间或文件访问权限。"
        }
    }
}

struct GlassBackground: NSViewRepresentable {
    func makeNSView(context: Context) -> NSVisualEffectView {
        let view = NSVisualEffectView()
        view.material = .sidebar
        view.blendingMode = .behindWindow
        view.state = .active
        return view
    }

    func updateNSView(_ view: NSVisualEffectView, context: Context) {}
}

struct TaskEditor: View {
    @Environment(\.dismiss) private var dismiss
    @State var task: NoteTask
    let categories: [String]
    let save: (NoteTask) -> Void
    @State private var hasDate: Bool
    @State private var date: Date

    init(task: NoteTask, categories: [String], save: @escaping (NoteTask) -> Void) {
        _task = State(initialValue: task)
        self.categories = categories
        self.save = save
        _hasDate = State(initialValue: task.scheduled != nil)
        _date = State(initialValue: task.scheduled ?? Date())
    }

    var body: some View {
        VStack(alignment: .leading, spacing: 13) {
            Text("事项安排").font(.title2.weight(.semibold))
            TextField("事项", text: $task.title)
            Picker("分类", selection: $task.category) {
                ForEach(categories, id: \.self) { Text($0).tag($0) }
            }
            Toggle("每天重复", isOn: $task.repeatsDaily)
            if !task.repeatsDaily {
                Toggle("安排日期", isOn: $hasDate)
                if hasDate {
                    DatePicker("日期", selection: $date, displayedComponents: .date)
                    Toggle("设定时间", isOn: $task.usesTime)
                }
            }
            if task.repeatsDaily || (hasDate && task.usesTime) {
                DatePicker("时间", selection: $date, displayedComponents: .hourAndMinute)
            }
            HStack {
                Spacer()
                Button("取消", role: .cancel) { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Button("保存") {
                    let calendar = Calendar.current
                    if task.repeatsDaily {
                        let start = task.scheduled ?? Date()
                        let time = calendar.dateComponents([.hour, .minute], from: date)
                        task.scheduled = calendar.date(bySettingHour: time.hour ?? 0, minute: time.minute ?? 0, second: 0, of: start)
                        task.usesTime = true
                    } else {
                        task.scheduled = hasDate ? (task.usesTime ? date : calendar.startOfDay(for: date)) : nil
                    }
                    task.title = task.title.trimmingCharacters(in: .whitespacesAndNewlines)
                    save(task)
                    dismiss()
                }
                .keyboardShortcut(.defaultAction)
                .disabled(task.title.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty)
            }
        }
        .padding(22)
        .frame(width: 340)
    }
}

struct DesktopNotesView: View {
    @ObservedObject var store: NoteStore
    @State private var category: String?
    @State private var destination = "收件箱"
    @State private var title = ""
    @State private var focused = false
    @State private var expanded: Set<TaskSection> = [.today]
    @State private var editing: NoteTask?
    @State private var showCategory = false
    @State private var categoryName = ""
    @State private var showArchive = false
    @AppStorage("finishedFirstRunGuide") private var finishedFirstRunGuide = false
    @State private var showFirstRunGuide = false
    @FocusState private var entryHasFocus: Bool
    @State private var now = Date()
    private let clock = Timer.publish(every: 20, on: .main, in: .common).autoconnect()

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            header
            if focused {
                let today = store.document.upcoming(now: now).filter { $0.section == .today }
                if today.isEmpty { Text("今天暂无待办").foregroundStyle(.secondary) }
                ForEach(Array(today.prefix(2))) { row($0) }
                Spacer(minLength: 0)
            } else {
                quickEntry
                overview
                Button("全部待办") { showArchive = true }
                    .buttonStyle(.plain)
                    .foregroundStyle(.secondary)
                    .font(.callout)
            }
        }
        .padding(14)
        .frame(minWidth: focused ? 285 : 370, idealWidth: focused ? 300 : 405,
            minHeight: focused ? 112 : 365, idealHeight: focused ? 135 : 425)
        .background(GlassBackground())
        .background(WindowSizer(focused: focused))
        .onReceive(clock) { now = $0 }
        .onAppear {
            if !finishedFirstRunGuide { showFirstRunGuide = true }
        }
        .sheet(isPresented: $showFirstRunGuide, onDismiss: {
            finishedFirstRunGuide = true
            entryHasFocus = true
        }) {
            FirstRunGuide()
        }
        .sheet(item: $editing) { task in
            TaskEditor(task: task, categories: store.document.categories) { edited in
                store.update { document in
                    if let index = document.tasks.firstIndex(where: { $0.id == edited.id }) {
                        document.tasks[index] = edited
                    }
                }
            }
        }
        .sheet(isPresented: $showArchive) { archive }
        .alert("新建分类", isPresented: $showCategory) {
            TextField("名称", text: $categoryName)
            Button("取消", role: .cancel) {}
            Button("保存") {
                let name = categoryName.trimmingCharacters(in: .whitespacesAndNewlines)
                if !name.isEmpty && !store.document.categories.contains(name) {
                    store.update { $0.categories.append(name) }
                }
            }
        }
        .alert("便笺提示", isPresented: Binding(
            get: { store.message != nil }, set: { if !$0 { store.message = nil } }
        )) { Button("确定") { store.message = nil } }
        message: { Text(store.message ?? "") }
    }

    private var header: some View {
        HStack {
            Text(now.formatted(.dateTime.month().day().weekday(.abbreviated).hour().minute()))
                .font(.callout).foregroundStyle(.secondary)
            Spacer()
            if !focused {
                Menu {
                    Button("全部分类") { category = nil }
                    ForEach(store.document.categories, id: \.self) { name in
                        Button(name) { category = name }
                    }
                    Divider()
                    Button("新建分类") { categoryName = ""; showCategory = true }
                } label: {
                    Label(category ?? "全部", systemImage: "line.3.horizontal.decrease")
                        .lineLimit(1)
                }
            }
            if !focused {
                Button { showFirstRunGuide = true } label: {
                    Image(systemName: "questionmark.circle")
                }
                .help("使用引导")
                .accessibilityLabel("使用引导")
            }
            Button(focused ? "回总览" : "专注") { focused.toggle() }
        }
    }

    private var quickEntry: some View {
        HStack {
            Picker("分类", selection: $destination) {
                ForEach(store.document.categories, id: \.self) { Text($0).tag($0) }
            }
            .labelsHidden()
            .frame(width: 86)
            TextField("记一条事项", text: $title).focused($entryHasFocus).onSubmit(add)
            Button("记下", action: add)
        }
    }

    private var overview: some View {
        let items = store.document.upcoming(category: category, now: now)
        return ScrollView {
            VStack(alignment: .leading, spacing: 7) {
                ForEach(TaskSection.allCases, id: \.self) { section in
                    let entries = items.filter { $0.section == section }
                    DisclosureGroup("\(section.rawValue) · \(entries.count)", isExpanded: Binding(
                        get: { expanded.contains(section) },
                        set: { if $0 { expanded.insert(section) } else { expanded.remove(section) } }
                    )) {
                        if entries.isEmpty { Text("暂无事项").foregroundStyle(.secondary).padding(.top, 4) }
                        ForEach(entries) { row($0) }
                    }
                    .padding(9)
                    .background(.white.opacity(0.28), in: RoundedRectangle(cornerRadius: 8))
                }
            }
        }
    }

    private var archive: some View {
        VStack(alignment: .leading, spacing: 10) {
            HStack {
                Text("全部待办").font(.headline)
                Spacer()
                Button("关闭") { showArchive = false }
            }
            TabView {
                List(store.document.upcoming(now: now)) { row($0) }
                    .tabItem { Text("未完成") }
                List(completedRows, id: \.id) { entry in
                    VStack(alignment: .leading) {
                        Text(entry.title)
                        Text(entry.date.formatted(.dateTime.month().day())).font(.caption).foregroundStyle(.secondary)
                    }
                }
                .tabItem { Text("已完成") }
            }
        }
        .padding(16)
        .frame(width: 380, height: 385)
    }

    private struct ArchiveEntry {
        let id: String
        let title: String
        let date: Date
    }

    private var completedRows: [ArchiveEntry] {
        store.document.tasks.flatMap { task -> [ArchiveEntry] in
            let dates = task.repeatsDaily ? task.completedDays : task.completed.map { [$0] } ?? []
            return dates.map { ArchiveEntry(id: task.id.uuidString + String($0.timeIntervalSinceReferenceDate),
                title: task.title + " · " + task.category, date: $0) }
        }.sorted { $0.date > $1.date }
    }

    private func add() {
        let value = title.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty else { return }
        let task = NoteTask(title: value, category: destination)
        store.update { $0.tasks.append(task) }
        if store.document.tasks.contains(where: { $0.id == task.id }) {
            title = ""
            editing = task
        }
    }

    private func row(_ item: Occurrence) -> some View {
        HStack(spacing: 7) {
            Button {
                store.update { $0.finish(item) }
            } label: {
                Image(systemName: "square")
            }
            .buttonStyle(.plain)
            .accessibilityLabel("完成 " + item.task.title)
            .disabled(item.task.repeatsDaily && item.section == .future)
            Button {
                if showArchive {
                    showArchive = false
                    DispatchQueue.main.async { editing = item.task }
                } else { editing = item.task }
            } label: {
                Text(item.task.title).lineLimit(1)
            }
            .buttonStyle(.plain)
            Spacer(minLength: 2)
            if let due = item.due {
                Text(item.section == .today && item.task.usesTime
                    ? due.formatted(.dateTime.hour().minute())
                    : due.formatted(.dateTime.month().day()))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
        }
        .padding(.vertical, 3)
        .help(item.task.category)
    }
}

struct WindowSizer: NSViewRepresentable {
    let focused: Bool

    final class Coordinator {
        var applied: Bool?
    }

    func makeCoordinator() -> Coordinator { Coordinator() }
    func makeNSView(context: Context) -> NSView { NSView() }
    func updateNSView(_ view: NSView, context: Context) {
        let coordinator = context.coordinator
        DispatchQueue.main.async {
            guard let window = view.window, coordinator.applied != focused else { return }
            coordinator.applied = focused
            let size = focused ? NSSize(width: 300, height: 135) : NSSize(width: 405, height: 425)
            let old = window.frame
            var frame = window.frameRect(forContentRect: NSRect(origin: .zero, size: size))
            frame.origin = NSPoint(x: old.minX, y: old.maxY - frame.height)
            if let screen = window.screen { frame = window.constrainFrameRect(frame, to: screen) }
            window.setFrame(frame, display: true, animate: window.isVisible)
            window.isMovableByWindowBackground = true
        }
    }
}

@main
@MainActor
struct DesktopNotesMacApp: App {
    @StateObject private var store = NoteStore()

    var body: some Scene {
        Window("桌面便笺", id: "desktop-notes") {
            DesktopNotesView(store: store)
        }
        .defaultSize(width: 405, height: 425)
    }
}
