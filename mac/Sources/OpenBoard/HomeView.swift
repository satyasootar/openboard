import OpenBoardCore
import SwiftUI

/// Across all projects: what is overdue, what is due this week, what is in progress, and each project's progress.
struct HomeView: View {
    let model: AppModel
    @ViewState private var pageWidth: CGFloat = 0

    private var open: [TaskItem] {
        model.tasks.filter { $0.status != .done }
    }

    private var overdue: [TaskItem] {
        open.filter { $0.dueDate.map(Day.isOverdue) ?? false }.sorted { ($0.dueDate ?? "") < ($1.dueDate ?? "") }
    }

    private var dueThisWeek: [TaskItem] {
        let horizon = Day.string(daysFromToday: 7)
        return open
            .filter { task in task.dueDate.map { !Day.isOverdue($0) && $0 <= horizon } ?? false }
            .sorted { ($0.dueDate ?? "") < ($1.dueDate ?? "") }
    }

    private var inProgress: [TaskItem] {
        open.filter { $0.status == .doing }
    }

    private var greeting: String {
        switch Calendar.current.component(.hour, from: .now) {
        case 5..<12: "Good morning"
        case 12..<18: "Good afternoon"
        default: "Good evening"
        }
    }

    var body: some View {
        if model.projects.isEmpty {
            ContentUnavailableView {
                Label("No Projects Yet", systemImage: "square.stack.3d.up")
            } description: {
                Text("Create a project to start planning, or import data with File > Import.")
            } actions: {
                Button("New Project") { model.beginNewProject() }
                    .glassButton(prominent: true)
            }
        } else {
            ScrollView {
                VStack(alignment: .leading, spacing: 20) {
                    VStack(alignment: .leading, spacing: 4) {
                        Text(greeting).font(.largeTitle.weight(.semibold))
                        Text(Date.now.formatted(date: .complete, time: .omitted))
                            .foregroundStyle(.secondary)
                    }
                    // The page uses the window's width: a wide one has room for the three lists side by side.
                    if pageWidth >= WidePage.minWidth {
                        HStack(alignment: .top, spacing: 16) {
                            overdueCard
                            dueThisWeekCard
                            inProgressCard(isCompact: true)
                        }
                    } else {
                        HStack(alignment: .top, spacing: 16) {
                            overdueCard
                            dueThisWeekCard
                        }
                        inProgressCard(isCompact: false)
                    }
                    Card(title: "Projects", symbol: "square.stack.3d.up") {
                        LazyVGrid(columns: [GridItem(.adaptive(minimum: 240), spacing: 12)], spacing: 12) {
                            ForEach(model.projects, id: \.id) { project in
                                ProjectProgressTile(model: model, project: project)
                            }
                        }
                    }
                }
                .padding(28)
                .frame(maxWidth: .infinity, alignment: .leading)
            }
            .onGeometryChange(for: CGFloat.self) { $0.size.width } action: { pageWidth = $0 }
        }
    }

    private var overdueCard: some View {
        TaskListCard(model: model, title: "Overdue", symbol: "exclamationmark.circle",
                     tasks: Array(overdue.prefix(8)), empty: "Nothing overdue.", showsProject: true)
    }

    private var dueThisWeekCard: some View {
        TaskListCard(model: model, title: "Due this week", symbol: "calendar",
                     tasks: Array(dueThisWeek.prefix(8)), empty: "Nothing due this week.",
                     showsProject: true)
    }

    private func inProgressCard(isCompact: Bool) -> some View {
        TaskListCard(model: model, title: "In progress", symbol: "circle.lefthalf.filled",
                     tasks: Array(inProgress.prefix(10)), empty: "Nothing in progress.", showsProject: true,
                     isCompact: isCompact)
    }
}

private struct ProjectProgressTile: View {
    let model: AppModel
    let project: Project

    var body: some View {
        let tasks = model.tasks.filter { $0.projectId == project.id }
        let progress = TaskProgress(tasks)
        Button {
            model.destination = .project(project.id)
        } label: {
            VStack(alignment: .leading, spacing: 10) {
                HStack(spacing: 8) {
                    ProjectTile(icon: project.icon, size: 24)
                    Text(project.name).font(.callout.weight(.semibold)).lineLimit(1)
                    Spacer()
                    Text(project.key).font(.caption2.weight(.semibold).monospaced()).foregroundStyle(.tertiary)
                }
                ProgressBar(fraction: progress.fraction, tint: Palette.color(project.color))
                HStack {
                    Text("\(progress.total - progress.done) open")
                    Spacer()
                    Text(progress.percent)
                }
                .font(.caption)
                .foregroundStyle(.secondary)
            }
            .padding(12)
            .liquidGlass(in: RoundedRectangle(cornerRadius: 14, style: .continuous), interactive: true)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}
