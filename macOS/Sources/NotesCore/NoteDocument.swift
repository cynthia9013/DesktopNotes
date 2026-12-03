import Foundation

public enum TaskSection: String, CaseIterable {
    case overdue = "之前未完成"
    case today = "今天"
    case future = "明天及以后"
    case unscheduled = "未安排"
}

public struct NoteTask: Codable, Identifiable, Equatable {
    public var id = UUID()
    public var title: String
    public var category: String
    public var scheduled: Date?
    public var usesTime = false
    public var repeatsDaily = false
    public var completed: Date?
    public var completedDays: [Date] = []

    public init(title: String, category: String) {
        self.title = title
        self.category = category
    }
}

public struct Occurrence: Identifiable {
    public var id: String { task.id.uuidString + ":" + String(due?.timeIntervalSinceReferenceDate ?? 0) }
    public let task: NoteTask
    public let due: Date?
    public let section: TaskSection
}

public struct NoteDocument: Codable {
    public var categories = ["收件箱", "工作", "学习", "生活"]
    public var tasks: [NoteTask] = []

    public init() {}

    public func upcoming(category: String? = nil, now: Date = Date(), calendar: Calendar = .current) -> [Occurrence] {
        let today = calendar.startOfDay(for: now)
        var rows: [Occurrence] = []
        for task in tasks where category == nil || task.category == category {
            guard task.completed == nil || task.repeatsDaily else { continue }
            guard let scheduled = task.scheduled else {
                rows.append(Occurrence(task: task, due: nil, section: .unscheduled))
                continue
            }
            func append(_ date: Date) {
                let day = calendar.startOfDay(for: date)
                let section: TaskSection = day < today ? .overdue : day == today ? .today : .future
                rows.append(Occurrence(task: task, due: date, section: section))
            }
            let start = calendar.startOfDay(for: scheduled)
            guard task.repeatsDaily && start <= today else {
                append(scheduled)
                continue
            }
            let completed = Set(task.completedDays.map { calendar.startOfDay(for: $0) })
            let time = calendar.dateComponents([.hour, .minute], from: scheduled)
            var day = start
            while day <= today {
                if !completed.contains(day), let date = calendar.date(bySettingHour: time.hour ?? 0,
                    minute: time.minute ?? 0, second: 0, of: day) {
                    append(date)
                }
                guard let tomorrow = calendar.date(byAdding: .day, value: 1, to: day) else { break }
                day = tomorrow
            }
            if completed.contains(today), day > today, let date = calendar.date(bySettingHour: time.hour ?? 0,
                minute: time.minute ?? 0, second: 0, of: day) { append(date) }
        }
        return rows.enumerated().sorted { left, right in
            if left.element.section == .today && right.element.section == .today &&
                left.element.task.usesTime != right.element.task.usesTime {
                return left.element.task.usesTime
            }
            let a = left.element.due ?? .distantFuture
            let b = right.element.due ?? .distantFuture
            return a == b ? left.offset < right.offset : a < b
        }.map { $0.element }
    }

    public mutating func finish(_ occurrence: Occurrence, now: Date = Date(), calendar: Calendar = .current) {
        guard let index = tasks.firstIndex(where: { $0.id == occurrence.task.id }) else { return }
        if tasks[index].repeatsDaily, let due = occurrence.due {
            let day = calendar.startOfDay(for: due)
            guard day <= calendar.startOfDay(for: now) else { return }
            if !tasks[index].completedDays.contains(where: { calendar.isDate($0, inSameDayAs: day) }) {
                tasks[index].completedDays.append(day)
            }
        } else {
            tasks[index].completed = tasks[index].completed ?? now
        }
    }
}
