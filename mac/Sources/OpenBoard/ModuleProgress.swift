import OpenBoardCore
import SwiftUI

/// One part of a progress ring: the work items in one lane (all the Done lanes count as one part).
/// `step` numbers the In Progress lanes in board order, 0 first; it picks the part's color.
struct ProgressPart {
    let name: String
    let status: TaskStatus
    let count: Int
    var step = 0
}

/// What a module's progress ring shows. The Windows app has the same rules in C#
/// (`ModuleProgress.cs`); change both together.
struct ModuleProgress {
    /// The parts in ring order, clockwise from the top: Done, then the In Progress lanes with the
    /// one nearest Done first (Testing before In Progress). To Do and Backlog items are the rest
    /// of `total`: the empty track. Parts without items are left out.
    let parts: [ProgressPart]
    let total: Int

    /// A module without work items: an empty ring. (Not `none`: that reads as a missing optional.)
    static let empty = ModuleProgress([], lanes: [])

    init(_ tasks: [TaskItem], lanes: [Lane]) {
        var parts: [ProgressPart] = []
        let done = tasks.filter { $0.status == .done }.count
        if done > 0 { parts.append(ProgressPart(name: "Done", status: .done, count: done)) }
        let doing = lanes.filter { $0.status == .doing }.sorted { $0.sortOrder < $1.sortOrder }
        for step in doing.indices.reversed() {
            let count = tasks.filter { $0.status == .doing && $0.laneId == doing[step].id }.count
            if count > 0 { parts.append(ProgressPart(name: doing[step].name, status: .doing, count: count, step: step)) }
        }
        // A lane list that is behind the tasks (another project, a failed read) still counts them.
        let unplaced = tasks.filter { task in task.status == .doing && !doing.contains { $0.id == task.laneId } }.count
        if unplaced > 0 { parts.append(ProgressPart(name: "In Progress", status: .doing, count: unplaced)) }
        self.parts = parts
        total = tasks.count
    }

    /// "4 Done · 1 Testing · 2 In Progress · 3 not started", for the ring's tooltip.
    var summary: String {
        if total == 0 { return "No work items" }
        var words = parts.map { "\($0.count) \($0.name)" }
        let rest = total - parts.reduce(0) { $0 + $1.count }
        if rest > 0 { words.append("\(rest) not started") }
        return words.joined(separator: " · ")
    }
}

extension AppModel {
    /// The progress of every module of a project that has work items, by module id: one pass over
    /// the project's work items for all the rings of a sidebar page.
    func moduleProgress(forProject projectID: String) -> [String: ModuleProgress] {
        let lanes = lanes(forProject: projectID)
        let byModule = Dictionary(grouping: tasks(forProject: projectID).filter { $0.moduleId != nil }, by: { $0.moduleId ?? "" })
        return byModule.mapValues { ModuleProgress($0, lanes: lanes) }
    }
}

/// A module's progress as a ring the size of an icon: Done in green from the top, then each
/// In Progress lane (see `ModuleProgress`), on a faint track for what hasn't started.
struct ProgressRing: View {
    let progress: ModuleProgress
    var size: CGFloat = 14

    private static let thickness: CGFloat = 2.5

    var body: some View {
        ZStack {
            Circle().stroke(Color.primary.opacity(0.22), lineWidth: Self.thickness)
            ForEach(arcs) { arc in
                Circle()
                    .trim(from: arc.from, to: arc.to)
                    .stroke(arc.color, lineWidth: Self.thickness)
                    // A trimmed circle starts at three o'clock; the ring starts at the top.
                    .rotationEffect(.degrees(-90))
            }
        }
        // A stroke is centered on its circle: keep its outer half inside the frame.
        .padding(Self.thickness / 2)
        .frame(width: size, height: size)
        .accessibilityHidden(true)
    }

    private struct Arc: Identifiable {
        let id: Int
        let from: CGFloat
        let to: CGFloat
        let color: Color
    }

    private var arcs: [Arc] {
        guard progress.total > 0 else { return [] }
        var arcs: [Arc] = []
        var start: CGFloat = 0
        for (index, part) in progress.parts.enumerated() {
            let end = min(start + CGFloat(part.count) / CGFloat(progress.total), 1)
            // The first In Progress lane takes the accent, the lanes after it toward Done orange.
            let color: Color = part.status == .done ? .green : (part.step == 0 ? .accentColor : .orange)
            arcs.append(Arc(id: index, from: start, to: end, color: color.opacity(part.step > 1 ? 0.6 : 1)))
            start = end
        }
        return arcs
    }
}
