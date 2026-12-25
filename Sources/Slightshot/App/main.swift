import AppKit

// CI verifies framework linkage without claiming ownership or requesting permissions.
if CommandLine.arguments.contains("--verify-runtime-linkage") {
    print("Slightshot runtime linkage verified")
    exit(EXIT_SUCCESS)
}

let commandInbox: ApplicationCommandInbox
do {
    commandInbox = try ApplicationCommandInbox(directory: ApplicationCommandInbox.userDirectory())
} catch {
    Log.app.error("Slightshot could not claim command ownership: \(error.localizedDescription, privacy: .public)")
    exit(EXIT_FAILURE)
}

let app = SlightshotApplication.shared
app.mainMenu = EditMenu.makeMainMenu()
let delegate = AppDelegate(launchCommand: LaunchCommand(arguments: CommandLine.arguments), inbox: commandInbox)
app.delegate = delegate
app.setActivationPolicy(.accessory)
withExtendedLifetime(delegate) { app.run() }
