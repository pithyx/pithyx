---
title: 'Store'
description: 'Die App Store Schritt für Schritt: eine App finden und installieren, festlegen, wer sie nutzen darf, sie aktuell halten, eine Version zurückgehen und sie entfernen.'
status: ready
audience: admin
sidebar:
  order: 21
---

Im **Store** findet, installiert, aktualisiert und entfernt ein Administrator Apps. Eine installierte App erscheint im Pithyx-Menü bei allen, die sie nutzen dürfen. Diese Seite zeigt die üblichen Schritte; wie Kataloge, Sonderrechte und die Container hinter den Apps funktionieren, steht unter [Apps und der Store](/de/docs/admin/apps-and-store/).

![Der Store auf der Seite Entdecken mit einer hervorgehobenen App und den neuesten Apps darunter](../../../../../assets/screenshots/store.de.webp)

_Entdecken zeigt, was in den eingeschalteten Katalogen neu ist._

## Eine App installieren

1. Öffne den **Store** im Pithyx-Menü. Stöbere unter **Entdecken**, **Alle Apps** oder in einer Kategorie, oder suche nach dem Namen.
2. Klick auf die App, um mehr zu erfahren: was sie macht, was sie aus der Box hinausschickt, welche Sprachen sie spricht und was ihr Entwickler dazu sagt.
3. Wähle **Installieren**. Der Dialog zeigt, was die App auf deiner Box tun will, und unter **Wer sie nutzen darf** legst du fest, wer sie sieht.
4. Bei der ersten App fragt der Store auch nach dem **Pool für App-Daten**. Dort speichert jede App ihre Daten, und er lässt sich nicht ändern, solange eine App installiert ist oder es ein Container-Projekt gibt.
5. Manche Apps fragen nach Ordnern, eine Foto-App zum Beispiel nach deinen Bildern. Du wählst sie im letzten Schritt aus.
6. Wähle **App öffnen**, oder öffne sie im Pithyx-Menü.

Eine App mit dem Abzeichen **Nicht kompatibel** läuft auf deiner Box nicht; ihre Seite sagt, warum. Eine App, die in keinem Katalog steht, kommt aus einer Datei: **Installiert** > **Aus Datei installieren**. Installiere eine Datei nur, wenn du dem vertraust, der sie gemacht hat, denn niemand hat sie geprüft.

## Eine installierte App ändern

Klick unter **Installiert** auf die App. Ihre Seite hat alles über sie:

- **Wer sie nutzen darf**: alle, nur Administratoren oder Gruppen und Benutzer, die du auswählst.
- **Berechtigungen**: Schalte aus, was die App nicht tun soll.
- **Ordner**: die Ordner, die du ihr gegeben hast.
- **Nutzer können die App öffnen**: Schalte es aus, um die App anzuhalten, ohne etwas zu verlieren.
- **Protokolle**: ausführlichere Meldungen im [Protokoll-Center](/de/docs/apps/log-center/), während du ein Problem suchst.

## Updates

**Updates** zeigt die Apps mit einer neueren Version. Die Box schaut einmal am Tag nach und sagt den Administratoren Bescheid; unter **Wenn ein Katalog eine neuere Version hat** kannst du Updates auch von selbst installieren lassen. Ein Update, das mehr Rechte will als vorher, wartet immer auf dich.

Macht eine App nach einem Update Probleme, bietet ihre Seite **Zurück zu** mit der Version davor. Auch die Daten der App gehen auf diesen Moment zurück; was sie seit dem Update gespeichert hat, ist also weg.

## Eine App entfernen

**Deinstallieren** auf der Seite der App fragt, was mit ihren Daten passiert. **Daten behalten** lässt sie auf dem Pool, und eine neue Installation findet sie wieder. **Daten löschen** entfernt sie endgültig. Ordner, die du der App gegeben hast, bleiben in jedem Fall.

## Die Daten der Apps sichern

Ein Update hebt den Stand davor auf denselben Platten auf; das hilft nicht, wenn die Platten kaputtgehen. Nimm deine Apps in ein [Box-Backup](/de/docs/apps/backup/box-backups/#apps) auf, dann liegen ihre Daten auch auf einem anderen Gerät.
