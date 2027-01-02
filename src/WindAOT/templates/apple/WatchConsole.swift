// A watch-only app has no UIApplicationMain. Keep the SwiftUI scene alive
// and run Main exactly once, even if the view disappears and reappears.
import Foundation
import SwiftUI

@MainActor
private final class WindSession: ObservableObject {
    @Published var result: Int32?

    init() {
        // Darwin workqueue threads reject pthread_kill. The collector uses
        // signals to park managed threads on watchOS, so own the pthread.
        let thread = Thread {
            let code = autoreleasepool {
                __managed__Main(CommandLine.argc, CommandLine.unsafeArgv)
            }
            fflush(nil)
            FileHandle.standardError.write(Data("[WindAOT] Main returned \(code)\n".utf8))
            DispatchQueue.main.async { self.result = code }
        }
        thread.name = "WindAOT.Main"
        thread.stackSize = 2 * 1024 * 1024
        thread.start()
    }
}

@main
struct WindWatchApp: App {
    @StateObject private var session = WindSession()

    var body: some Scene {
        WindowGroup {
            VStack {
                Text(ProcessInfo.processInfo.processName).font(.headline)
                if let code = session.result {
                    Text("Exit code \(code)").monospacedDigit()
                } else {
                    ProgressView()
                }
            }
        }
    }
}
