import OpenBoardCore
import SwiftUI

/// How wide a day is on the Gantt timeline.
enum GanttZoom: String, CaseIterable, Identifiable {
    case days, weeks, months

    var id: Self { self }

    var title: String {
        switch self {
        case .days: "Days"
        case .weeks: "Weeks"
        case .months: "Months"
        }
    }

    var dayWidth: CGFloat {
        switch self {
        case .days: 30
        case .weeks: 12
        case .months: 4
        }
    }
}

private enum GanttMetrics {
    static let rowHeight: CGFloat = 34
    static let headerHeight: CGFloat = 46
    static let namesWidth: CGFloat = 280
    /// How many work items without dates the list under the timeline shows.
    static let unscheduledLimit = 30
}

/// The Gantt layout of the Board tab: one row per dated work item, a bar from its start date to its
/// due date on a day scale, grouped by module. `Gantt.plan` decides what goes where; this draws it.
/// Read-only: a click opens the work item, and its dates change in the task panel.
struct GanttView: View {
    let model: AppModel
    @AppStorage(SettingKey.doneWindow) private var doneWindow: DoneWindow = .month
    // ponytail: the zoom lasts until the layout goes away; make it a setting if it should be remembered.
    @ViewState private var zoom = GanttZoom.days
    @ViewState private var scrollPosition = ScrollPosition(edge: .leading)
    @ViewState private var viewportWidth: CGFloat = 0

    var body: some View {
        let today = Gantt.calendar.startOfDay(for: .now)
        let tasks = model.lanes.flatMap { model.visibleTasks(in: $0, doneCutoff: doneWindow.cutoffMillis) }
        let chart = Gantt.plan(tasks, modules: model.modules, today: today)
        // Today sits three days in from the left.
        let todayX = max(0, CGFloat(chart.offset(today) - 3) * zoom.dayWidth)
        ScrollView {
            VStack(alignment: .leading, spacing: 16) {
                if chart.groups.isEmpty {
                    ContentUnavailableView(
                        "No Dates Yet", systemImage: "calendar",
                        description: Text("Give a work item a start date and a due date in its panel to see it on the timeline.")
                    )
                    .frame(maxWidth: .infinity)
                    .padding(.vertical, 32)
                } else {
                    HStack(spacing: 10) {
                        Menu {
                            Picker("Zoom", selection: $zoom) {
                                ForEach(GanttZoom.allCases) { Text($0.title).tag($0) }
                            }
                            .pickerStyle(.inline)
                        } label: {
                            Label(zoom.title, systemImage: "plus.magnifyingglass")
                        }
                        .glassMenu()
                        .help("Zoom")
                        Button("Today") { scrollPosition.scrollTo(x: todayX) }
                            .glassButton()
                            .help("Scroll to today")
                    }
                    GanttTimeline(
                        model: model, chart: chart, today: today, zoom: zoom,
                        viewportWidth: viewportWidth, scrollPosition: $scrollPosition
                    )
                }
                if !chart.unscheduled.isEmpty {
                    unscheduled(chart.unscheduled)
                }
            }
            .padding(16)
        }
        .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { viewportWidth = $0 }
        // Another project or another zoom starts at today again.
        .onChange(of: "\(model.selectedProject?.id ?? "") \(zoom.rawValue)", initial: true) {
            scrollPosition.scrollTo(x: todayX)
        }
    }

    private func unscheduled(_ tasks: [TaskItem]) -> some View {
        Card(title: "Without dates · \(tasks.count)", symbol: "calendar.badge.minus") {
            VStack(alignment: .leading, spacing: 2) {
                ForEach(tasks.prefix(GanttMetrics.unscheduledLimit), id: \.id) { task in
                    Button {
                        model.selectedTaskID = task.id
                    } label: {
                        WorkItemRow(model: model, task: task, isCompact: true)
                            .padding(.horizontal, 6)
                            .contentShape(Rectangle())
                    }
                    .buttonStyle(RowButtonStyle())
                    .contextMenu { TaskMenu(model: model, task: task) }
                }
                if tasks.count > GanttMetrics.unscheduledLimit {
                    Text("+\(tasks.count - GanttMetrics.unscheduledLimit) more on the board")
                        .font(.caption)
                        .foregroundStyle(.secondary)
                        .padding(.horizontal, 6)
                        .padding(.top, 6)
                }
            }
        }
    }
}

/// The marks of the timeline's scale: month names and day numbers above, lines and weekend shading
/// behind the rows. Worked out once per draw, outside the views.
private struct GanttScale {
    struct Mark: Identifiable {
        let id: Int
        let x: CGFloat
        let text: String
        var isToday = false
    }

    var months: [Mark] = []
    var numbers: [Mark] = []
    var monthLines: [CGFloat] = []
    var dayLines: [CGFloat] = []
    /// The left edge of each Saturday.
    var weekends: [CGFloat] = []

    // ponytail: one pass and one label per day; fine for a few years of days, thin it out past that.
    init(from: Date, days: Int, today: Date, zoom: GanttZoom) {
        let calendar = Gantt.calendar
        let dayWidth = zoom.dayWidth
        let monthName: Date.FormatStyle.Symbol.Month = zoom == .months ? .abbreviated : .wide
        for day in 0..<days {
            let date = Gantt.day(from, plus: day)
            let x = CGFloat(day) * dayWidth
            let dayOfMonth = calendar.component(.day, from: date)
            // 1 is Sunday, 7 is Saturday.
            let weekday = calendar.component(.weekday, from: date)
            // Weekends are shaded where a day is wide enough to tell.
            if zoom != .months && weekday == 7 { weekends.append(x) }
            // Days are wide enough that a month's name scrolls out of sight; it shows again mid-month.
            if day == 0 || dayOfMonth == 1 || (zoom == .days && dayOfMonth == 16) {
                // The first name gives way to a month that starts right after it.
                if let last = months.last, x - last.x < 110 { months.removeLast() }
                months.append(Mark(id: day, x: x, text: date.formatted(.dateTime.month(monthName).year())))
                if day > 0 && dayOfMonth == 1 { monthLines.append(x) }
            }
            guard zoom == .days || (zoom == .weeks && weekday == 2) else { continue }
            dayLines.append(x)
            numbers.append(Mark(id: day, x: x, text: "\(dayOfMonth)", isToday: calendar.isDate(date, inSameDayAs: today)))
        }
    }
}

/// The names column and, beside it, the timeline, which scrolls sideways.
private struct GanttTimeline: View {
    let model: AppModel
    let chart: GanttChart
    let today: Date
    let zoom: GanttZoom
    /// The page's width: the timeline has at least as many days as fill it.
    let viewportWidth: CGFloat
    @Binding var scrollPosition: ScrollPosition

    var body: some View {
        let dayWidth = zoom.dayWidth
        // At least as many days as fill the page, so a zoomed-out timeline isn't a strip on the left.
        let room = max(viewportWidth - 32 - GanttMetrics.namesWidth - 1, 0)
        let days = max(chart.days, Int((room / dayWidth).rounded(.up)))
        let width = CGFloat(days) * dayWidth
        let rows = chart.groups.reduce(0) { $0 + $1.bars.count + 1 }
        let bodyHeight = CGFloat(rows) * GanttMetrics.rowHeight
        let scale = GanttScale(from: chart.from, days: days, today: today, zoom: zoom)
        let shape = RoundedRectangle(cornerRadius: 14, style: .continuous)
        HStack(alignment: .top, spacing: 0) {
            names
            Color.primary.opacity(0.12)
                .frame(width: 1, height: GanttMetrics.headerHeight + bodyHeight)
            ScrollView(.horizontal) {
                VStack(alignment: .leading, spacing: 0) {
                    header(scale, width: width)
                    ForEach(chart.groups) { group in
                        Color.primary.opacity(0.05)
                            .frame(width: width, height: GanttMetrics.rowHeight)
                        ForEach(group.bars) { bar in
                            barRow(bar, width: width)
                        }
                    }
                }
                .background(alignment: .topLeading) { grid(scale, width: width, bodyHeight: bodyHeight) }
                .overlay(alignment: .topLeading) { todayLine(bodyHeight: bodyHeight) }
                // Room for a scroll bar that is always shown.
                .padding(.bottom, 14)
            }
            .scrollPosition($scrollPosition)
        }
        .clipShape(shape)
        .liquidGlass(in: shape)
    }

    // MARK: Names

    private var names: some View {
        VStack(alignment: .leading, spacing: 0) {
            Color.clear
                .frame(height: GanttMetrics.headerHeight)
                .overlay(alignment: .bottom) { Color.primary.opacity(0.12).frame(height: 1) }
            ForEach(chart.groups) { group in
                HStack(spacing: 8) {
                    Image(systemName: "shippingbox")
                    Text(group.module?.name ?? "No module")
                        .lineLimit(1)
                }
                .font(.system(size: 12, weight: .semibold))
                .foregroundStyle(.secondary)
                .padding(.horizontal, 12)
                .frame(maxWidth: .infinity, alignment: .leading)
                .frame(height: GanttMetrics.rowHeight)
                .background(Color.primary.opacity(0.05))
                ForEach(group.bars) { bar in
                    nameRow(bar.task)
                }
            }
        }
        .frame(width: GanttMetrics.namesWidth, alignment: .leading)
    }

    /// A tap target, not a `Button`, like the sidebar's rows: one per dated work item.
    private func nameRow(_ task: TaskItem) -> some View {
        HStack(spacing: 8) {
            KindIcon(kind: task.kind, size: 14)
            Text(model.identifier(of: task))
                .font(.system(size: 12, weight: .medium).monospacedDigit())
                .foregroundStyle(.secondary)
            Text(task.title)
                .font(.system(size: 13))
                .lineLimit(1)
                .foregroundStyle(task.status == .done ? .secondary : .primary)
            Spacer(minLength: 0)
        }
        .padding(.horizontal, 8)
        .frame(height: GanttMetrics.rowHeight - 4)
        .background(
            RoundedRectangle(cornerRadius: 6, style: .continuous)
                .fill(model.selectedTaskID == task.id ? Color.primary.opacity(0.07) : .clear)
        )
        .contentShape(Rectangle())
        .onTapGesture { model.selectedTaskID = task.id }
        .contextMenu { TaskMenu(model: model, task: task) }
        .accessibilityElement(children: .combine)
        .accessibilityAddTraits(.isButton)
        .padding(.horizontal, 4)
        .frame(height: GanttMetrics.rowHeight)
    }

    // MARK: Timeline

    /// The scale: months above, days below.
    private func header(_ scale: GanttScale, width: CGFloat) -> some View {
        ZStack(alignment: .topLeading) {
            ForEach(scale.months) { mark in
                Text(mark.text)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundStyle(.secondary)
                    .fixedSize()
                    .padding(.leading, mark.x + 6)
                    .padding(.top, 5)
            }
            ForEach(scale.numbers) { mark in
                Text(mark.text)
                    .font(.system(size: 11, weight: mark.isToday ? .semibold : .regular))
                    .foregroundStyle(mark.isToday ? AnyShapeStyle(Color.accentColor) : AnyShapeStyle(.tertiary))
                    .fixedSize()
                    // A day's number sits over its column; a week's beside its line.
                    .frame(width: zoom == .days ? zoom.dayWidth : nil)
                    .padding(.leading, zoom == .days ? mark.x : mark.x + 4)
                    .padding(.top, 25)
            }
        }
        .frame(width: width, height: GanttMetrics.headerHeight, alignment: .topLeading)
    }

    /// Weekend shading and the lines of the days and months, three shapes behind all the rows.
    private func grid(_ scale: GanttScale, width: CGFloat, bodyHeight: CGFloat) -> some View {
        let top = GanttMetrics.headerHeight
        let dayWidth = zoom.dayWidth
        return ZStack(alignment: .topLeading) {
            Path { path in
                for x in scale.weekends {
                    path.addRect(CGRect(x: x, y: top, width: min(2 * dayWidth, width - x), height: bodyHeight))
                }
            }
            .fill(Color.primary.opacity(0.04))
            Path { path in
                for x in scale.dayLines {
                    path.addRect(CGRect(x: x, y: top - 6, width: 1, height: bodyHeight + 6))
                }
            }
            .fill(Color.primary.opacity(0.06))
            Path { path in
                for x in scale.monthLines {
                    path.addRect(CGRect(x: x, y: 0, width: 1, height: top + bodyHeight))
                }
                path.addRect(CGRect(x: 0, y: top - 1, width: width, height: 1))
            }
            .fill(Color.primary.opacity(0.12))
        }
    }

    /// Today, over the rows.
    private func todayLine(bodyHeight: CGFloat) -> some View {
        Rectangle()
            .fill(Color.accentColor)
            .frame(width: 2, height: bodyHeight + 4)
            .padding(.leading, CGFloat(chart.offset(today)) * zoom.dayWidth + zoom.dayWidth / 2 - 1)
            .padding(.top, GanttMetrics.headerHeight - 4)
            .allowsHitTesting(false)
    }

    private func barRow(_ bar: GanttBar, width: CGFloat) -> some View {
        let task = bar.task
        let dayWidth = zoom.dayWidth
        let length = Gantt.days(from: bar.start, to: bar.end) + 1
        return HStack(spacing: 8) {
            RoundedRectangle(cornerRadius: 4, style: .continuous)
                .fill(color(of: task))
                .frame(width: max(CGFloat(length) * dayWidth - 4, 8), height: 18)
                .help("\(model.identifier(of: task)) \(task.title)\n\(dates(of: task))")
                .onTapGesture { model.selectedTaskID = task.id }
            Text(task.title)
                .font(.system(size: 12))
                .foregroundStyle(.secondary)
                .fixedSize()
        }
        .padding(.leading, CGFloat(chart.offset(bar.start)) * dayWidth + 2)
        .frame(width: width, height: GanttMetrics.rowHeight, alignment: .leading)
        .clipped()
    }

    /// Done is green, overdue red, in progress the accent, and not started gray.
    private func color(of task: TaskItem) -> Color {
        if task.status == .done { return .green.opacity(0.6) }
        if task.dueDate.map(Day.isOverdue) ?? false { return .red }
        return task.status == .doing ? .accentColor : .secondary.opacity(0.6)
    }

    private func dates(of task: TaskItem) -> String {
        switch (task.startDate, task.dueDate) {
        case (let start?, let due?): "\(Day.label(for: start)) – \(Day.label(for: due))"
        case (let start?, nil): "Starts \(Day.label(for: start))"
        case (nil, let due?): "Due \(Day.label(for: due))"
        default: ""
        }
    }
}
