# Stack-Pack: WPF (.NET, Windows)

Gilt, wenn `docs/stack.md` unter „Stack-Packs" `wpf` nennt. Der Job-Container ist Linux: WPF kompiliert dort, startet aber nicht. Alles, was echtes Windows braucht, läuft über `factory-windows` auf einem Windows-Runner von GitHub Actions.

## Struktur
- Logik und ViewModels in Projekten mit `net10.0`, ohne WPF-Typen. Ihre Tests laufen direkt im Container, schnell und ohne Actions-Minuten.
- Nur Views und der Start der App in `net10.0-windows` mit `UseWPF` und `EnableWindowsTargeting=true` (sonst baut es nicht unter Linux).
- Tests, die Windows brauchen, bekommen `[Trait("Category", "Windows")]`. Im Container laufen sie nicht: `dotnet test --filter "Category!=Windows"`.

## UI-Tests und Screenshots
- FlaUI (`FlaUI.UIA3`) in einem eigenen Testprojekt mit `net10.0-windows`. Der Test startet die echte `.exe`, bedient sie und prüft das sichtbare Ergebnis.
- Im UI-Testprojekt steht `<IsTestProject Condition="!$([MSBuild]::IsOSPlatform('Windows'))">false</IsTestProject>`. Sonst bricht `dotnet test` für die ganze Solution unter Linux ab, auch wenn alle UI-Tests herausgefiltert sind.
- Bedienelemente bekommen eine `AutomationProperties.AutomationId`. Danach suchen, nicht nach Texten.
- Auf Zustände warten (`Retry.WhileFalse`), keine festen Pausen.
- Screenshots mit `Capture.Element(window)` nach `SCREENSHOT_DIR`, ein sprechender Name pro Zustand.
- Nur Beispieldaten anzeigen: Screenshots und Protokolle sieht jeder, der das Repo sieht. Keine echten Nutzerdaten, keine Anmeldung, keine Zugangsdaten.
- Pro Akzeptanzkriterium bzw. User Story mit sichtbarem Verhalten ein UI-Test mit Screenshot.
- Vollständiges Beispiel: `examples/wpf-mini` im Factory-Repo.

## Windows-Lauf
`.github/workflows/factory-windows.yml` muss auf dem **Standard-Branch** liegen, sonst lässt er sich nicht starten:

```yaml
name: Factory Windows
on:
  workflow_dispatch:   # startet nur auf Anforderung, spart Actions-Minuten
permissions:
  contents: read
jobs:
  windows:
    runs-on: windows-latest
    timeout-minutes: 20
    env:
      SCREENSHOT_DIR: ${{ github.workspace }}\screenshots
    steps:
      - uses: actions/checkout@v7
      - uses: actions/setup-dotnet@v6
        with:
          dotnet-version: 10.0.x
      - run: dotnet test -c Release
      - uses: actions/upload-artifact@v7
        if: always()
        with:
          name: screenshots
          path: screenshots
          if-no-files-found: ignore
          retention-days: 14
```

`.factory/setup.json`: `windows` als **letzter** Check, `"preview": false`, kein `dev`:

```json
{
  "preview": false,
  "checks": {
    "test": "dotnet test -c Release --filter \"Category!=Windows\"",
    "windows": "factory-windows"
  }
}
```

- `factory-verify` startet den Lauf mit. Er testet den **gepushten** Commit, also erst committen und pushen. Rufe `factory-verify` mit einem Bash-Timeout von 3600000 ms auf: Die Wartezeit auf einen Runner kommt zur Laufzeit dazu.
- Actions-Minuten sind begrenzt. Erst alle anderen Checks einzeln grün bekommen, dann `factory-verify`. Ein grüner Lauf auf demselben Commit wird wiederverwendet.
- Rot: Ursache in `/work/windows/<commit>/log.txt` und in den Screenshots suchen.
- Exit 75 heißt: kein Runner frei oder Zeitlimit. Das liegt nicht am Code. Nichts umbauen, sondern `factory-report failed "Kein Windows-Runner verfügbar"` melden; ein Kommentar im Issue startet später neu.
- Den Workflow nur ändern, wenn die Aufgabe es verlangt, und nie, um einen roten Lauf grün zu bekommen.

## Bau: Screenshots in den PR
Sieh dir die Bilder aus `/work/windows/<commit>/` selbst an und prüfe Darstellung und Inhalt. Die wichtigen lädst du hoch:
`factory-screenshot /work/windows/<commit>/<bild>.png <name> "<worauf achten>"`

## Abnahme
Du kannst die App nicht selbst bedienen und änderst nichts am Code. Prüfe deshalb so:
1. `factory-verify` ausführen (nutzt den grünen Windows-Lauf dieses Commits oder startet einen neuen).
2. Pro Szenario den UI-Test lesen, der es abdeckt: Führt er die Schritte wirklich aus, und prüft er das erwartete Ergebnis? Dazu den Screenshot ansehen. Ein grüner Test, der das Szenario nicht prüft, zählt nicht.
3. Kein passender Test, obwohl das Szenario auf dem Runner testbar wäre → Befund: beschreibe das ungeprüfte Verhalten.
4. Nicht auf dem Runner prüfbar (echte Anmeldung, Hyper-V, fremde Rechner, Klang, Taskleiste …) → im Bericht unter **„Von Hand zu prüfen"** mit konkreten Schritten auflisten, nicht als bestanden zählen.
