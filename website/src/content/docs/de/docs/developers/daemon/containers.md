---
title: 'Container-Projekte'
description: 'Wie der Daemon Compose-Projekte neben den Store-Apps betreibt: Isolation, Rechte, freigegebene Ordner, Speicher und die API.'
status: ready
audience: developer
since: '1.5.0'
sidebar:
  order: 3
---

Ein Projekt ist eine Docker-Compose-Datei mit ihrer `.env` und ihrem Ordner, die ein Administrator der Box hinzufügt. Der Daemon führt Projekte neben den Store-Apps, aber getrennt von ihnen: Ein Projekt darf das ganze Compose-Format nutzen, läuft von Haus aus isoliert, und alles, was es darüber hinaus verlangt, wird gezeigt und erteilt statt abgelehnt. Diese Seite beschreibt das Modul `Containers`; wie du es auf dem Desktop benutzt, steht unter [Container](/de/docs/apps/containers/).

## Von der Datei zu den Containern

1. **Lesen.** `ComposeConfig` ruft für die Datei `docker compose config --format json` auf, deshalb funktionieren Variablen, Anker, `extends`, `include` und `env_file` wie in Compose. Der Aufruf läuft als der umgesetzte root der Container, nicht als root: Eine Datei, die `/etc/shadow` als `env_file` nennt, schlägt fehl, statt das Geheimnis in sich hineinzuziehen.
2. **Beurteilen.** `ProjectFile` listet die Dienste, die verlangten Rechte, wohin jeder Mount führt und die Variablen ohne Wert. Ein Dienst mit `build` wird mit [`containers.project.build_unsupported`](/de/docs/reference/errors/#containers.project.build_unsupported) abgelehnt; er braucht ein fertiges Image.
3. **Umschreiben.** `ProjectRewriter` macht daraus die Datei, die die Box ausführt. Gleiche Eingabe ergibt immer die gleiche Datei, deshalb erstellt Compose nur die Container neu, die sich geändert haben. Sie liegt im Projektordner unter `run/compose.json`.
4. **Ausführen.** `ProjectRuntime` lädt fehlende Images, hängt die freigegebenen Ordner ein und ruft `docker compose up` auf.

Was die umgeschriebene Datei ändert:

- Sie bekommt die Labels `com.pithyx.project` und `com.pithyx.service`; andere Labels, die mit `com.pithyx.` beginnen, fallen weg.
- Benannte Volumes werden zu Ordnern im Dataset des Projekts. Volumes mit anderem Treiber, mit Optionen oder mit `external` bleiben, wie sie sind.
- Netzwerke bekommen Bridges mit dem Namen `pp-<Projekt>-<Nummer>`, die die Firewall-Regeln kennen. `network_mode: bridge` bedeutet das Standardnetzwerk des Projekts, denn die Box hat kein `docker0`.
- Aus `restart: always` wird `unless-stopped`, damit ein angehaltenes Projekt angehalten bleibt, wenn Docker startet.
- Container ohne eigene Angabe zum Logging behalten so viel Ausgabe, wie das Projekt oder die Box erlaubt (standardmäßig 50 MB), in drei Dateien von Dockers Treiber `json-file`. Eine andere Größe erstellt die Container beim nächsten Start neu.

## Isolation

Container laufen in einem User-Namespace: root im Container ist auf der Box der Benutzer 1000000000. Sie erreichen das Internet und das lokale Netzwerk, aber nicht die Dienste der Box selbst (Desktop, SSH, SMB), außer die Einstellung `boxAccess` des Projekts ist an. Veröffentlichte Ports sind im lokalen Netzwerk offen und gehen an der [Firewall](/de/docs/admin/network/) der Box vorbei.

## Rechte

Was über die Isolation hinausreicht, ist ein Recht mit einer der [Risikostufen](/de/docs/admin/apps-and-store/#sonderrechte) der Store-Apps.

| Recht                                                                                                      | Verlangt durch                                                     | Stufe                                                                  |
| ---------------------------------------------------------------------------------------------------------- | ------------------------------------------------------------------ | ---------------------------------------------------------------------- |
| `host.full`                                                                                                | `privileged`                                                       | `critical`                                                             |
| `docker.socket.raw`                                                                                        | einen Mount des Docker-Sockets                                     | `critical`                                                             |
| `host.devices`                                                                                             | `device_cgroup_rules`                                              | `critical`                                                             |
| `device:<Pfad>`                                                                                            | `devices`                                                          | `critical` für Datenträger und Speicher, sonst wie bei Apps            |
| `path:<Pfad>`                                                                                              | einen Mount außerhalb von Projektordner und freigegebenen Ordnern  | `high`, `critical`, wenn der Dienst mit den Benutzern der Box läuft    |
| `mount:<Typ> <Gerät> <Optionen>` | ein Volume, dessen `driver_opts` einen Datenträger oder ein anderes Dateisystem der Box einhängen; `tmpfs`, `nfs` und `cifs` brauchen kein Recht | `critical` |
| `capability:<NAME>`                                                                                        | `cap_add`                                                          | `elevated` bis `critical`                                              |
| `host.network`, `host.pid`, `host.ipc`, `host.uts`, `host.cgroup`, `host.users`                            | den Modus `host`, beim Netzwerk auch Dockers Netzwerk `host`                                                   | `high`                                                                 |
| `host.interface`                                                                                           | ein Netzwerk mit `macvlan` oder `ipvlan`                           | `high`                                                                 |
| `container:<Name>`                                                                                         | den Anschluss an einen Container außerhalb des Projekts            | `high`                                                                 |
| `app.network:<Name>`                                                                                       | den Anschluss an das Netzwerk einer Store-App                      | `high`                                                                 |
| `project.files` | einen beschreibbaren Mount des Projektordners selbst, seiner `compose.yaml` oder seiner `.env` | `high` |
| `security:<Option>`                                                                                        | `security_opt`                                                     | `high`                                                                 |

Ein Dienst mit `privileged`, dem Netzwerk oder den Prozessen der Box oder dem Docker-Socket läuft mit den Benutzern der Box, weil Docker das in einem User-Namespace ablehnt. Dasselbe gilt für einen Dienst, der sich an dessen Netzwerk oder Prozesse anschließt.

Jedes Recht muss in der Anfrage genannt sein. Die Stufen `high` und `critical` brauchen eine erneute Passwortabfrage, `critical` auch den eingetippten Namen des Projekts. Rechte werden mit ihrer Stufe gespeichert: Hebt eine spätere Fassung der Datei die Stufe an, etwa weil der Dienst mit einem eingehängten Pfad privilegiert wird, fragt die Box erneut. Eine Datei, die in ihrem Ordner geändert wurde, startet nur mit den Rechten, die das Projekt schon hat ([`containers.project.rights_required`](/de/docs/reference/errors/#containers.project.rights_required)). Jede Erteilung steht im Audit-Protokoll.

Freigegebene Ordner sind keine Rechte. Ein Container, der die eigenen Dateien des Projekts beschreiben kann, könnte sich also beim nächsten Start jeden freigegebenen Ordner geben. Danach fragt `project.files`; ein Ordner daneben wie `./data` braucht nichts.

## Freigegebene Ordner

Ein Mount in einem freigegebenen Ordner braucht kein Recht. Jeder Dienst sieht die Gruppe des freigegebenen Ordners als die Gruppe seines eigenen Prozesses: Die Box legt unter `/run/pithyx/projects/<id>/` einen Bind-Mount mit umgesetzten IDs an (`X-mount.idmap`), und Dateien, die der Container schreibt, behalten auf der Platte die Gruppe des freigegebenen Ordners. Datasets innerhalb des Ordners, etwa der Ordner einer Server-Sicherung, gehören dazu; ein später angelegter erscheint nach dem nächsten Start des Projekts. Die Gruppe des Containers ist, in dieser Reihenfolge: die in `groups` für den Dienst gesetzte, die Gruppe in `user`, die Variable `PGID` (oder `GROUP_ID`, `GID`, `USERMAP_GID`, `USER_GID`, `APP_GID`), die Gruppe aus dem `USER` des Images oder 0.

Home-Ordner zählen hier nicht als freigegebene Ordner; einen einzuhängen ist ein `path:`-Recht. Links, die einen Mount, die `compose.yaml` oder die `.env` aus ihrem Ordner hinausführen, werden mit [`containers.project.folder_outside`](/de/docs/reference/errors/#containers.project.folder_outside) abgelehnt.

## Speicher

Projekte liegen auf dem App-Pool, demselben wie die Store-Apps; die erste App oder das erste Projekt legt ihn fest. Jedes Projekt hat das Dataset `<pool>/pithyx/projects/<name>`, eingehängt unter `/<pool>/.pithyx/projects/<name>`:

| Ordner     | Inhalt                                                                               |
| ---------- | ------------------------------------------------------------------------------------ |
| `files/`   | `compose.yaml`, `.env` und was daneben liegt; relative Pfade beginnen hier           |
| `volumes/` | Ein Ordner pro benanntem Volume                                                      |
| `run/`     | Die umgeschriebene Datei und die Liste ihrer Mounts, nur für root lesbar             |

Die Tabelle `container_projects` enthält nur, was die Box ohne den Pool wissen muss: Name, Rechte, Gruppen, die genutzten freigegebenen Ordner und ob das Projekt laufen soll. Beim Entfernen bleibt das Dataset eines Projekts oder wird mit seinen Snapshots gelöscht; freigegebene Ordner werden nie angefasst.

## Betrieb

`ProjectSupervisor` entscheidet, sobald sich Projekte oder Pools ändern; nichts fragt regelmäßig ab.

- Nach einem Neustart der Box hängt er die freigegebenen Ordner ein, startet Docker und dann jedes Projekt, das laufen soll. Nach einem Neustart nur des Daemons übernimmt er die laufenden.
- Ist der Pool eines freigegebenen Ordners gesperrt oder weg, halten die Projekte an, die ihn nutzen, und starten wieder, sobald er zurück ist. Eine Speicheraktion, die einen freigegebenen Ordner löscht, umbenennt oder exportiert, hält sie an, bis sie fertig ist.
- Ein Start, der aus einem vorübergehenden Grund fehlschlug, etwa weil eine Registry nicht erreichbar war, wird nach 1, 5 und 15 Minuten wiederholt. Endet ein Container später, entscheidet das `restart` seines Dienstes.
- Docker läuft, solange eine App mit Backend installiert ist oder es ein Projekt gibt, auch ein angehaltenes, denn dessen Container behalten ihre Ausgabe.

## Ausgabe

Docker bewahrt die Ausgabe der Container auf, die Box speichert nichts davon. `ContainerOutputs` liest sie über die Log-API der Engine, `ContainerOutput` macht daraus Zeilen mit Zeit und Stufe. Die Stufe ist die, die eine Zeile nennt (`level` eines JSON-Objekts, `level=` oder ein Stufenwort nahe am Anfang). Ob sie auf stdout oder stderr kam, sagt nichts, denn viele Programme schreiben alles nach stderr.

- `GET /api/containers/{id}/output` ist eine Seite mit den neuesten Zeilen vor einer Zeit, gefiltert nach Stufe und Text. `GET .../output/file` ist alles als Text.
- Das Topic `containers/output/<id>` bringt neue Zeilen in Stapeln von höchstens 500; `skipped` zählt, was wegfiel, weil ein Container schneller schreibt. Sein Snapshot hat keine Zeilen. Ein Client abonniert also zuerst, liest dann eine Seite und verwirft Live-Zeilen bis zur neuesten Zeit, die er hat. Die Box folgt einem Container nur, solange jemand das Topic abonniert hat.
- `DELETE .../output` setzt eine Marke in `container_output_marks`; Zeilen davor werden weder angezeigt noch heruntergeladen. Docker kann Ausgabe nicht löschen, sie verlässt die Platte also erst, wenn neuere Zeilen den Platz brauchen oder der Container neu erstellt wird.
- Mit `outputToLogs` folgt die Box den Containern des Projekts dauerhaft und schreibt ihre Zeilen als Quelle `project/<name>` ins Protokoll-Center, höchstens 100 pro Stapel.

## Terminals

`POST /api/containers/{id}/terminals` prüft das Recht, verlangt eine erneute Bestätigung, wenn der Container zu einer Store-App oder zu einem Projekt mit einem Recht der Stufe `high` oder `critical` gehört, und antwortet mit einem Ticket. Das Ticket öffnet einen WebSocket unter `/ws/containers/terminal?pithyx-ticket=<Ticket>`, einmal, innerhalb von 30 Sekunden und aus derselben Sitzung. Binäre Nachrichten sind Tasten und Ausgabe. Textnachrichten sind JSON: Der Client schickt `{"type":"resize","columns":120,"rows":40}`, die Box schickt `{"type":"exit","exitCode":0}` oder `{"type":"error","message":"..."}`, bevor sie schließt.

Das Terminal endet mit dem Socket, der Sitzung oder dem Recht des Administrators. Docker ließe seine Shell weiterlaufen, deshalb legt die Box dann auf und beendet sie zwei Sekunden später hart. Höchstens 32 Terminals sind gleichzeitig offen, und jedes steht im Audit-Protokoll (`containers.terminal.opened`).

## Auslastung und Symbole

`ContainerUsageMonitor` veröffentlicht CPU, Arbeitsspeicher, Netzwerk und die Zahl der Prozesse jedes laufenden Containers auf dem Topic `containers/usage`, alle 2 Sekunden und nur, solange jemand es abonniert hat. Er liest die Control Groups und die Netzwerkzähler des Kernels, es startet also kein Prozess und Docker wird nicht gefragt.

`ProjectIcons` speichert das Symbol eines Projekts in der Datenbank: den Namen eines Symbols des Desktops oder ein Bild mit höchstens 512 KB (PNG, JPEG, WebP, GIF, ICO oder SVG). `POST /api/containers/projects/{id}/icon/fetch` holt das Bild von der Weboberfläche des Projekts. Die Box fragt nur die Ports, die das Projekt veröffentlicht, über HTTP und HTTPS, und folgt keinem Link und keiner Weiterleitung an einen anderen Ort. Bilder werden so ausgeliefert, dass ein Skript in einer SVG-Datei nicht läuft.

## API

Alle Endpunkte sind für Administratoren; Einzelheiten stehen unter [Containers](/de/docs/reference/api/containers/).

- `POST /api/containers/projects/check` liest eine Datei, ohne etwas zu speichern: Dienste, Rechte, freigegebene Ordner und fehlende Variablen.
- `POST /api/containers/projects` und `PUT /api/containers/projects/{id}` legen ein Projekt an und ändern es, `DELETE` mit `data=keep` oder `data=delete` entfernt es.
- `start`, `stop` und `restart` gibt es für ein Projekt und für einen einzelnen Container.
- Jede Änderung läuft als [Job](/de/docs/developers/daemon/api/). Ein Projekt nimmt nur einen Job auf einmal an ([`containers.project.busy`](/de/docs/reference/errors/#containers.project.busy)).
- `PUT /api/containers/settings` legt fest, ob die App die Container der Store-Apps auflistet und wie viel Ausgabe ein Container behält; beides gilt für die ganze Box.
- `GET` und `PUT /api/containers/projects/{id}/icon` lesen und ersetzen das Bild, `PUT .../icon/symbol` setzt ein Symbol oder den Standard.
- Das Topic `containers` und `GET /api/containers` liefern jedes Projekt mit seinem Zustand und jeden Container, auch die der Store-Apps (`appId`).

In der Simulation liest `SimulatedCompose` die üblichen Formen einer Datei, ohne Anker, `extends`, `include` und `env_file`, und die Container sind erfunden.
