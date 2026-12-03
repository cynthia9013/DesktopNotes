import SwiftUI

struct FirstRunGuide: View {
    private struct Page {
        let icon: String
        let title: String
        let instructions: String
    }

    private let pages = [
        Page(icon: "square.and.pencil", title: "先记一条事项",
             instructions: "在总览输入一句话，例如「读十分钟书」。选一个分类，再点「记下」或按回车。"),
        Page(icon: "calendar", title: "安排到今天",
             instructions: "「安排」窗口会自动打开。选择今天并保存，就能在总览的「今天」看到它。也可以先留在未安排。"),
        Page(icon: "checkmark.square", title: "专注于下一件事",
             instructions: "点右上角「专注」，小窗只显示今天最靠前的两条。勾掉一条，下一条就会补上。")
    ]

    @State private var step = 0
    @Environment(\.dismiss) private var dismiss

    var body: some View {
        let page = pages[step]
        VStack(alignment: .leading, spacing: 16) {
            HStack {
                Label("桌面便笺", systemImage: "note.text")
                    .foregroundStyle(.secondary)
                Spacer()
                Text("第 \(step + 1) 步，共 \(pages.count) 步")
                    .font(.callout)
                    .foregroundStyle(.secondary)
            }

            VStack(alignment: .leading, spacing: 10) {
                Image(systemName: page.icon)
                    .font(.system(size: 30))
                    .foregroundStyle(.tint)
                    .accessibilityHidden(true)
                Text(page.title)
                    .font(.title2.weight(.semibold))
                    .accessibilityAddTraits(.isHeader)
                Text(page.instructions)
                    .fixedSize(horizontal: false, vertical: true)
            }
            .frame(maxWidth: .infinity, minHeight: 145, alignment: .topLeading)

            HStack {
                Button("跳过") { dismiss() }
                    .keyboardShortcut(.cancelAction)
                Spacer()
                if step > 0 {
                    Button("上一步") { step -= 1 }
                }
                Button(step == pages.count - 1 ? "开始记事" : "下一步") {
                    if step == pages.count - 1 {
                        dismiss()
                    } else {
                        step += 1
                    }
                }
                .buttonStyle(.borderedProminent)
                .keyboardShortcut(.defaultAction)
            }
        }
        .padding(24)
        .frame(width: 418)
    }
}
