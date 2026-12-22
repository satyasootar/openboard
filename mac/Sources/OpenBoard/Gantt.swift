import Foundation
import OpenBoardCore

/// One work item on the timeline, from its first to its last day, both included.
struct GanttBar: Identifiable {
    let task: TaskItem
    let start: Date
    let end: Date

    var id: String { task.id }
}

/// A module's dated work items; `module` is nil for the items without one.
struct GanttGroup: Identifiable {
    let module: Module?
    let bars: [GanttBar]

    var id: String { module?.id ?? "" }
}

/// What the Gantt layout draws: the days it spans, the bars by module, and the items without a date.
struct GanttChart {
    let from: Date
    let to: Date
    let groups: [GanttGroup]
    let unscheduled: [TaskItem]

    var days: Int { Gantt.days(from: from, to: to) + 1 }

    /// The day's column, counted from `from`.
    func offset(_ day: Date) -> Int { Gantt.days(from: from, to: day) }
}

/// The plan behind the Gantt layout. The Windows app has the same rules in C# (`Gantt.cs`); change
/// both together.
enum Gantt {
    /// The calendar `Day` reads `YYYY-MM-DD` with, so a day here is a day there.
    static let calendar = Calendar(identifier: .gregorian)

    /// Whole days from one day to another; negative when `to` is the earlier one.
    static func days(from: Date, to: Date) -> Int {
        calendar.dateComponents([.day], from: calendar.startOfDay(for: from), to: calendar.startOfDay(for: to)).day ?? 0
    }

    static func day(_ date: Date, plus days: Int) -> Date {
        calendar.date(byAdding: .day, value: days, to: date) ?? date
    }

    /// Lays out `tasks` (in board order, already filtered) on a timeline. A bar runs from the start
    /// date to the due date; an item with one of the two is a one-day mark on it; an item with
    /// neither is unscheduled. The timeline starts on a Monday at least a week before the first
    /// bar and today, and ends three weeks after the last.
    static func plan(_ tasks: [TaskItem], modules: [Module], today: Date) -> GanttChart {
        var bars: [GanttBar] = []
        var unscheduled: [TaskItem] = []
        for task in tasks {
            let start = Day.date(from: task.startDate)
            let due = Day.date(from: task.dueDate)
            guard let first = start ?? due else {
                unscheduled.append(task)
                continue
            }
            let last = due ?? first
            // The store refuses a start after the due date, but edits from another device arrive
            // one field at a time; such an item shows on the day it is due.
            bars.append(GanttBar(task: task, start: min(first, last), end: last))
        }
        let now = calendar.startOfDay(for: today)
        var from = day((bars.map(\.start) + [now]).min() ?? now, plus: -7)
        // Back to the Monday of that week (weekday 1 is Sunday).
        from = day(from, plus: -((calendar.component(.weekday, from: from) + 5) % 7))
        let to = day((bars.map(\.end) + [now]).max() ?? now, plus: 21)
        var groups = modules.map { module in
            GanttGroup(module: module, bars: bars.filter { $0.task.moduleId == module.id })
        }
        let moduleIDs = Set(modules.map(\.id))
        groups.append(GanttGroup(module: nil, bars: bars.filter { bar in
            bar.task.moduleId.map { !moduleIDs.contains($0) } ?? true
        }))
        return GanttChart(from: from, to: to, groups: groups.filter { !$0.bars.isEmpty }, unscheduled: unscheduled)
    }
}
