# Glasleiste

Eine eigene, schwebende Taskleiste aus Glas für Windows 11. Selbst gebaut, der komplette Code liegt hier offen.

## Was sie kann

- **Schwebende Glasleiste** unten in der Mitte, fast schwarz, mit runden Ecken und glänzendem Rand
- **Leuchtender Rand**, der der Maus rundherum folgt (oben, unten, links, rechts)
- **Deine angehefteten Programme** aus der normalen Windows-Taskleiste, mit Vergrößern beim Drüberfahren und Hüpfen beim Öffnen. Ein Punkt zeigt, welche Programme laufen.
- **Alle anderen offenen Apps** stehen dahinter, wie in der Windows-Taskleiste. Wird der Platz knapp, wird zuerst die Musikleiste schmaler, danach werden die Symbole kleiner.
- **Auf jedem Monitor:** Geh mit der Maus an den unteren Rand, und die Leiste ploppt dort auf
- **Start-Knopf**, der das normale Windows-Startmenü öffnet und mit dem zweiten Klick wieder schließt
- **Musik-Steuerung** für alles, was gerade spielt (Spotify, YouTube im Browser usw.), leuchtet beim Abspielen
- **Uhr und Datum**
- Versteckt sich automatisch bei Vollbild (Spiele, Filme)

## Installieren

1. Oben rechts auf **Releases** klicken (oder [hier](../../releases/latest)).
2. `Glasleiste.exe` herunterladen und doppelklicken.
3. Windows zeigt wahrscheinlich „Der Computer wurde durch Windows geschützt“. Das kommt, weil die App neu ist und nicht von einer großen Firma signiert wurde. Klick auf **Weitere Informationen** und dann **Trotzdem ausführen**.

Die App braucht keine Installation und keine Administrator-Rechte.

## Testmodus

In den Einstellungen gibt es den Schalter „Testmodus“. Dort landen neue Ideen zum Ausprobieren, Aus = Original.

## Extras

- Albumcover im Musik-Player, Leuchten in der Farbe des Covers
- Lautsprecher-Knopf neben der Uhr: Klick öffnet den Mixer (Gesamtlautstärke und jede App einzeln, mit Stummschalten), Mausrad darauf = Gesamtlautstärke
- Mausrad auf dem Musik-Player = Lautstärke nur der App, aus der die Musik kommt (wie im Lautstärkemixer)
- Mausrad auf einer App = durch ihre offenen Fenster blättern
- Mittlere Maustaste auf einer App = neues Fenster
- Doppelklick auf eine freie Stelle der Leiste = Desktop anzeigen

## Updates

Die Glasleiste aktualisiert sich selbst. Kurz nach dem Start und dann alle 30 Minuten schaut sie hier bei GitHub nach einer neuen Version (nicht, während ein Spiel oder Film im Vollbild läuft). Gibt es eine, wird sie heruntergeladen, mit der Prüfsumme kontrolliert und die Leiste startet kurz neu. Deine Einstellungen bleiben.

Abschalten oder sofort suchen: über das Symbol im Infobereich („Automatisch aktualisieren“, „Jetzt nach Updates suchen“).

Damit der Austausch klappt, leg die `Glasleiste.exe` am besten in einen eigenen Ordner, z. B. `Dokumente\Glasleiste`.

## Was die App auf deinem PC macht (und was nicht)

- Sie stellt die Windows-Taskleiste auf „automatisch ausblenden“ und beim Beenden wieder zurück.
- Sie liest deine angehefteten Programme und startet sie, wenn du draufklickst.
- Sie beendet Programme nur, wenn du bei ihnen „Task beenden“ anklickst.
- Sie speichert ihre Einstellungen in `%AppData%\Glasleiste`.
- Nur wenn du „Mit Windows starten“ anhakst, trägt sie sich in den Autostart ein (abhaken entfernt es wieder).
- Ins Internet geht sie nur zu github.com, um nach Updates zu schauen.
- Sie löscht keine Dateien von dir, liest keine Passwörter, braucht keine Administrator-Rechte und schickt keine Daten weg.

## Bedienen

- **Klick auf eine App:** Ist sie schon offen, kommt ihr Fenster nach vorne (oder wird verkleinert, wenn es schon vorne ist). Sonst wird sie gestartet.
- **Drüberfahren:** Nach einem kurzen Moment erscheint eine Vorschau der offenen Fenster. Klick auf eine Vorschau holt das Fenster, das ✕ schließt es.
- **Rechtsklick auf eine App:** Neues Fenster, Liste der offenen Fenster, Fenster schließen, Task beenden, verschieben, entfernen. Bei Apps, die nur offen sind: „An die Leiste anheften“.
- **Task beenden:** Beendet die App komplett, auch wenn sie nach dem Schließen unsichtbar weiterläuft (Discord, Steam usw.). Erst wird sie normal geschlossen und kann noch speichern, nach etwa 3 Sekunden wird beendet, was von ihr noch läuft. Fragt sie, ob gespeichert werden soll, wartet die Leiste auf deine Antwort, ein zweites „Task beenden“ wartet nicht mehr. Andere Programme, die sie gestartet hat (Spiele, Browser), laufen weiter.
- **Sortieren:** Angeheftetes Symbol gedrückt halten und nach links oder rechts ziehen. Der Start-Knopf bleibt immer links, Apps, die nur offen sind, stehen immer hinten.
- **Uhr anklicken:** Kalender. Ein zweiter Klick schließt ihn wieder, genauso bei Lautstärke und Einstellungen.
- **Ausblenden:** Auf dem Desktop bleibt die Leiste stehen. In Apps versteckt sie sich und ploppt auf, wenn du mit der Maus an den unteren Bildschirmrand gehst (nicht in Vollbild-Spielen). Abschaltbar in den Einstellungen.
- **Mehrere Monitore:** Es gibt eine Leiste, sie zieht auf den Monitor um, an dessen unteren Rand du mit der Maus gehst. Ist die Maus wieder weg, geht sie zurück auf den Hauptmonitor. Dauerhaft stehen bleibt sie nur dort. Läuft auf einem Monitor ein Vollbild-Spiel oder Film, klappt es auf den anderen trotzdem. Das Startmenü öffnet Windows immer auf dem Hauptmonitor.

- **Rechtsklick auf die Leiste**: Programme neu laden, Vergrößern an/aus, Beenden
- **Symbol unten rechts im Infobereich** (neben WLAN und Lautstärke, eventuell hinter dem Pfeil ^): Windows-Taskleiste ausblenden an/aus, Mit Windows starten, Beenden
- Die Glasleiste ersetzt die Windows-Taskleiste komplett, die alte kommt auch am unteren Rand nicht mehr hoch.
- **Umschalten:** Der winzige Punkt rechts an der Glasleiste wechselt zur normalen Windows-Leiste. Dort sitzt dann unten links ein winziger Punkt, der zurück zur Glasleiste wechselt. Ein Linksklick auf das Symbol im Infobereich schaltet auch um.
- **Einstellungen:** Die drei winzigen Punkte links an der Glasleiste. Dort: Leuchtstärke, Leuchtfarbe, Glas-Helligkeit, Vergrößern, unscharfes Glas an/aus (am Anfang aus, weil Windows die Unschärfe eckig zeichnet), Autostart, Updates.
- Falls die Windows-Leiste nach einem Absturz versteckt bleibt: Glasleiste starten und über den Punkt umschalten, oder im Task-Manager „Windows-Explorer“ neu starten.
- Beim ersten Start übernimmt die Leiste die angehefteten Programme aus deiner normalen Taskleiste, in derselben Reihenfolge, auch Store-Apps. Später nochmal: Rechtsklick → „Aus Windows-Taskleiste übernehmen“.
- **Programm hinzufügen:** Rechtsklick auf die Leiste → „Programm hinzufügen …“. Dort sind alle Apps, auch Store-Apps wie WhatsApp, Xbox oder Microsoft Store. Oder zieh eine Verknüpfung bzw. .exe direkt auf die Symbole. Oder öffne die App, Rechtsklick auf ihr Symbol → „An die Leiste anheften“.
- **Reihenfolge und Entfernen:** Rechtsklick auf ein Symbol → „Nach links“, „Nach rechts“ oder „Aus der Leiste entfernen“.
- Die Symbole bleiben die echten Symbole der Apps, sie liegen nur auf Glas-Kacheln.

## Wieder entfernen

Symbol im Infobereich → „Glasleiste vom PC entfernen …“. Das beendet die Leiste, löscht Einstellungen und Autostart-Eintrag und stellt die Windows-Taskleiste wie vorher ein. Danach nur noch `Glasleiste.exe` löschen.

Deine normale Taskleiste wird von der Glasleiste nie verändert: angeheftete Apps und Reihenfolge bleiben immer, wie sie sind. Nur „automatisch ausblenden“ wird an- und wieder ausgeschaltet. Falls die Taskleiste doch mal versteckt bleibt: Rechtsklick auf den Desktop-Rand unten → Taskleisteneinstellungen → „Taskleiste automatisch ausblenden“ abhaken.

## Einstellungen und Probleme

Einstellungen und ein Fehlerprotokoll liegen unter `%AppData%\Glasleiste` (in die Adresszeile vom Datei-Explorer eingeben).

## Vorschau

Im Ordner `preview` liegt eine Vorschau zum Ausprobieren im Browser. Sie zeigt den ersten Entwurf, die App sieht inzwischen etwas anders aus.
