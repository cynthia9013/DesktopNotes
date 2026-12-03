import Foundation
import XCTest
@testable import NotesCore

final class NotesCoreTests: XCTestCase {
    func testMissedOccurrenceAndTodayStayIndependent() throws {
        var calendar = Calendar(identifier: .gregorian)
        calendar.timeZone = try XCTUnwrap(TimeZone(secondsFromGMT: 0))
        let today = try XCTUnwrap(calendar.date(from: DateComponents(year: 2026, month: 12, day: 3)))
        let yesterday = try XCTUnwrap(calendar.date(byAdding: .day, value: -1, to: today))
        var task = NoteTask(title: "每日单词", category: "学习")
        task.repeatsDaily = true
        task.usesTime = true
        task.scheduled = yesterday.addingTimeInterval(19 * 3600)
        var document = NoteDocument()
        document.tasks = [task]
        let pending = document.upcoming(now: today, calendar: calendar)
        XCTAssertEqual(pending.map { $0.section }, [.overdue, .today])
        document.finish(pending[0], now: today, calendar: calendar)
        XCTAssertEqual(document.upcoming(now: today, calendar: calendar).map { $0.section }, [.today])
        document.finish(pending[1], now: today, calendar: calendar)
        XCTAssertEqual(document.upcoming(now: today, calendar: calendar).map { $0.section }, [.future])
    }

    func testLocalJSONRoundTripKeepsCategoryAndDate() throws {
        var document = NoteDocument()
        var task = NoteTask(title: "交报告", category: "工作")
        task.scheduled = Date(timeIntervalSince1970: 1_800_000_000)
        document.tasks = [task]
        let restored = try JSONDecoder().decode(NoteDocument.self, from: JSONEncoder().encode(document))
        XCTAssertEqual(restored.tasks, [task])
        XCTAssertEqual(restored.upcoming(category: "学习").count, 0)
    }
}
