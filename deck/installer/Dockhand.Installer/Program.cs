using InstallKit;

// Per-machine MSI built with InstallKit (WixSharp). Installs the single-file Dockhand.exe,
// registers the logon task for every user and starts the deck for the user installing it.
return InstallerHost.Run(args, plan =>
{
    plan.Msi(MsiBuilder.Create("Dockhand")
        .WithManufacturer("lucavoit")
        .WithUpgradeCode("6a4f2d1e-8c3b-4e7a-9f15-2b6d0c8e4a73") // never change this
        .WithMainExecutable("Dockhand.exe")
        .Content(c => c.Payload("Dockhand.Host"))
        .Appearance(a => a.Modern().AccentColor("#38BDF8"))
        .Lifecycle(l => l
            // The deck runs in the background and holds its exe: end it before files change.
            .CloseApplication("Dockhand.exe", true, 5)
            // Logon task for all users (needs the elevated part of the install).
            .RunAfterInstall("Dockhand.exe", "autostart enable --all-users")
            // Start it now, as the installing user, so nobody has to log off first.
            .RunAfterInstall("Dockhand.exe", "start", c => { c.Elevated = false; c.CheckExitCode = false; })
            .RunBeforeUninstall("Dockhand.exe", "autostart disable", c => c.CheckExitCode = false)));
});
