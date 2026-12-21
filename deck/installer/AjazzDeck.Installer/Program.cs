using InstallKit;

// Per-machine MSI built with InstallKit (WixSharp). Installs the single-file AjazzDeck.exe,
// registers the logon task for every user and starts the deck for the user installing it.
return InstallerHost.Run(args, plan =>
{
    plan.Msi(MsiBuilder.Create("Ajazz Deck")
        .WithManufacturer("lucavoit")
        .WithUpgradeCode("6a4f2d1e-8c3b-4e7a-9f15-2b6d0c8e4a73") // never change this
        .WithMainExecutable("AjazzDeck.exe")
        .Content(c => c.Payload("AjazzDeck.Host"))
        .Appearance(a => a.Modern().AccentColor("#38BDF8"))
        .Lifecycle(l => l
            // The deck runs in the background and holds its exe: end it before files change.
            .CloseApplication("AjazzDeck.exe", true, 5)
            // Logon task for all users (needs the elevated part of the install).
            .RunAfterInstall("AjazzDeck.exe", "autostart enable --all-users")
            // Start it now, as the installing user, so nobody has to log off first.
            .RunAfterInstall("AjazzDeck.exe", "start", c => { c.Elevated = false; c.CheckExitCode = false; })
            .RunBeforeUninstall("AjazzDeck.exe", "autostart disable", c => c.CheckExitCode = false)));
});
