# -*- coding: utf-8 -*-
# The source of every translation. English key -> (cs, es, de, fr, it).
#
# Regenerate src/Lang<Language>.cs after editing (Python is only needed for this, not to build):
#     python tools/translations.py src
#
# A key is the exact English text the code passes to Lang.T / Lang.F or to a Settings-dialog builder.
# Strings that read the same in every language are listed in IDENTITY and need no entry.
# Strings that read the same in every language (CPU, GPU, OK, language names, ...) are deliberately
# absent: the lookup falls back to the English key, which is already right.

T = {
"(not present)": ("(není k dispozici)", "(no presente)", "(nicht vorhanden)", "(absent)", "(non presente)"),
"0 = fit as many as the window width allows. Shared with Fans.": (
  "0 = tolik, kolik se vejde do šířky okna. Společné se stránkou Ventilátory.",
  "0 = tantos como quepan en el ancho de la ventana. Compartido con Ventiladores.",
  "0 = so viele, wie in die Fensterbreite passen. Gilt auch für Lüfter.",
  "0 = autant que la largeur de la fenêtre le permet. Partagé avec Ventilateurs.",
  "0 = quanti ne entrano nella larghezza della finestra. Condiviso con Ventole."),
"About": ("O aplikaci", "Acerca de", "Info", "À propos", "Informazioni"),
"About {0}": ("O aplikaci {0}", "Acerca de {0}", "Über {0}", "À propos de {0}", "Informazioni su {0}"),
"Accurate CPU temperature": ("Přesná teplota CPU", "Temperatura de CPU precisa", "Genaue CPU-Temperatur", "Température CPU précise", "Temperatura CPU precisa"),
"Add a shortcut to your Startup folder.": (
  "Přidá zástupce do složky Po spuštění.", "Añade un acceso directo a la carpeta Inicio.",
  "Legt eine Verknüpfung im Autostart-Ordner an.", "Ajoute un raccourci dans le dossier Démarrage.",
  "Aggiunge un collegamento alla cartella Esecuzione automatica."),
"Advanced": ("Pokročilé", "Avanzado", "Erweitert", "Avancé", "Avanzate"),
"Always on top": ("Vždy navrchu", "Siempre visible", "Immer im Vordergrund", "Toujours au premier plan", "Sempre in primo piano"),
"At": ("Od", "En", "Ab", "Dès", "Da"),
"Bold": ("Tučně", "Negrita", "Fett", "Gras", "Grassetto"),
"Bytes is what file managers show; bits is what internet plans are sold in.": (
  "Bajty ukazují správci souborů, v bitech se prodává internetové připojení.",
  "Los bytes son lo que muestran los exploradores de archivos; los bits, lo que venden las tarifas de internet.",
  "Bytes zeigen Dateimanager an, in Bits werden Internettarife verkauft.",
  "Les octets sont ce qu'affichent les gestionnaires de fichiers ; les bits, ce que vendent les forfaits Internet.",
  "I byte sono ciò che mostrano i file manager; i bit sono ciò in cui si vendono le offerte internet."),
"Cancel": ("Zrušit", "Cancelar", "Abbrechen", "Annuler", "Annulla"),
"Changes apply live.  Cancel reverts them.": (
  "Změny platí hned.  Zrušit je vrátí.", "Se aplica al instante.  Cancelar lo deshace.",
  "Wirkt sofort.  Abbrechen nimmt es zurück.", "Appliqué aussitôt.  Annuler revient en arrière.",
  "Effetto immediato.  Annulla lo ripristina."),
"Check = visible.  Select an item and use ▲ ▼ to reorder.": (
  "Zaškrtnuto = viditelné.  Vyberte položku a pořadí změňte ▲ ▼.",
  "Marcado = visible.  Selecciona un elemento y usa ▲ ▼ para reordenar.",
  "Haken = sichtbar.  Eintrag wählen und mit ▲ ▼ verschieben.",
  "Coché = visible.  Sélectionnez un élément et utilisez ▲ ▼ pour réordonner.",
  "Spuntato = visibile.  Seleziona una voce e usa ▲ ▼ per riordinare."),
"Check the components to show as tiles.  ▲ ▼ sets their order.": (
  "Zaškrtněte součásti, které se mají zobrazit jako dlaždice.  ▲ ▼ mění pořadí.",
  "Marca los componentes que se mostrarán como mosaicos.  ▲ ▼ fija el orden.",
  "Komponenten ankreuzen, die als Kacheln erscheinen.  ▲ ▼ legt die Reihenfolge fest.",
  "Cochez les composants à afficher en tuiles.  ▲ ▼ fixe leur ordre.",
  "Spunta i componenti da mostrare come riquadri.  ▲ ▼ ne stabilisce l'ordine."),
"Check the fans to show.  ▲ ▼ sets their order.": (
  "Zaškrtněte ventilátory, které se mají zobrazit.  ▲ ▼ mění pořadí.",
  "Marca los ventiladores que se mostrarán.  ▲ ▼ fija el orden.",
  "Lüfter ankreuzen, die angezeigt werden.  ▲ ▼ legt die Reihenfolge fest.",
  "Cochez les ventilateurs à afficher.  ▲ ▼ fixe leur ordre.",
  "Spunta le ventole da mostrare.  ▲ ▼ ne stabilisce l'ordine."),
"Chipset & others": ("Čipset a ostatní", "Chipset y otros", "Chipsatz & andere", "Chipset et autres", "Chipset e altri"),
"Clock": ("Hodiny", "Reloj", "Uhr", "Horloge", "Orologio"),
"Clock & date": ("Hodiny a datum", "Reloj y fecha", "Uhr & Datum", "Horloge et date", "Orologio e data"),
"Colour": ("Barva", "Color", "Farbe", "Couleur", "Colore"),
"colour": ("barva", "color", "Farbe", "couleur", "colore"),
"Contact me": ("Napsat autorovi", "Contactar", "Kontakt", "Me contacter", "Contattami"),
"CPU graph": ("Graf CPU", "Gráfico de CPU", "CPU-Diagramm", "Graphique CPU", "Grafico CPU"),
"Dark": ("Tmavý", "Oscuro", "Dunkel", "Sombre", "Scuro"),
"Date": ("Datum", "Fecha", "Datum", "Date", "Data"),
"Date / weekday": ("Datum / den", "Fecha / día", "Datum / Wochentag", "Date / jour", "Data / giorno"),
"Defaults": ("Výchozí nastavení", "Valores predeterminados", "Standardwerte", "Valeurs par défaut", "Valori predefiniti"),
"Degrees Celsius, whichever unit is displayed.": (
  "Ve stupních Celsia, ať se zobrazuje jakákoli jednotka.", "Grados Celsius, sea cual sea la unidad mostrada.",
  "Grad Celsius, unabhängig von der angezeigten Einheit.", "Degrés Celsius, quelle que soit l'unité affichée.",
  "Gradi Celsius, qualunque sia l'unità mostrata."),
"Diagnostics": ("Diagnostika", "Diagnóstico", "Diagnose", "Diagnostic", "Diagnostica"),
"DISK": ("DISK", "DISCO", "DISK", "DISQUE", "DISCO"),
"DISK graph": ("Graf disku", "Gráfico de disco", "Disk-Diagramm", "Graphique disque", "Grafico disco"),
"Disks": ("Disky", "Discos", "Laufwerke", "Disques", "Dischi"),
"Disks need no driver; GPU works where the graphics driver reports it.": (
  "Disky nepotřebují žádný ovladač; GPU funguje tam, kde ho hlásí ovladač grafiky.",
  "Los discos no necesitan controlador; la GPU funciona donde el controlador gráfico la informa.",
  "Laufwerke brauchen keinen Treiber; die GPU funktioniert, wo der Grafiktreiber sie meldet.",
  "Les disques n'ont besoin d'aucun pilote ; le GPU fonctionne là où le pilote graphique le signale.",
  "I dischi non richiedono driver; la GPU funziona dove il driver grafico la segnala."),
"Display": ("Zobrazení", "Visualización", "Anzeige", "Affichage", "Visualizzazione"),
"Download series colour.": ("Barva křivky stahování.", "Color de la serie de descarga.", "Farbe der Download-Kurve.", "Couleur de la courbe de téléchargement.", "Colore della serie di download."),
"Draw the date in bold.": ("Zobrazit datum tučně.", "Mostrar la fecha en negrita.", "Datum fett darstellen.", "Afficher la date en gras.", "Mostra la data in grassetto."),
"Draw the drive labels in bold.": ("Zobrazit popisky jednotek tučně.", "Mostrar las etiquetas de unidad en negrita.", "Laufwerksbezeichnungen fett darstellen.", "Afficher les libellés des lecteurs en gras.", "Mostra le etichette delle unità in grassetto."),
"Draw the weekday in bold.": ("Zobrazit den v týdnu tučně.", "Mostrar el día de la semana en negrita.", "Wochentag fett darstellen.", "Afficher le jour de la semaine en gras.", "Mostra il giorno della settimana in grassetto."),
"DRIVES": ("JEDNOTKY", "UNIDADES", "LAUFWERKE", "LECTEURS", "UNITÀ"),
"Drives": ("Jednotky", "Unidades", "Laufwerke", "Lecteurs", "Unità"),
"Drives & processes": ("Jednotky a procesy", "Unidades y procesos", "Laufwerke & Prozesse", "Lecteurs et processus", "Unità e processi"),
"Each section's own options live on the matching page.": (
  "Vlastní volby každé sekce najdete na příslušné stránce.", "Las opciones de cada sección están en su página correspondiente.",
  "Die Optionen jedes Abschnitts stehen auf der passenden Seite.", "Les options propres à chaque section sont sur la page correspondante.",
  "Le opzioni di ogni sezione si trovano nella pagina corrispondente."),
"Exit": ("Ukončit", "Salir", "Beenden", "Quitter", "Esci"),
"Fan speeds live on the motherboard's controller chip, so they need the sensor driver plus the switch below. Many laptops expose none even then; the section stays hidden when there is nothing to show.": (
  "Otáčky ventilátorů jsou na řídicím čipu základní desky, takže potřebují ovladač senzorů a přepínač níže. Mnoho notebooků je nevystavuje ani tak; sekce zůstane skrytá, když není co zobrazit.",
  "Las velocidades de los ventiladores están en el chip controlador de la placa base, así que necesitan el controlador de sensores y el interruptor de abajo. Muchos portátiles no las ofrecen ni así; la sección se oculta cuando no hay nada que mostrar.",
  "Lüfterdrehzahlen liegen auf dem Controller-Chip des Mainboards und brauchen daher den Sensortreiber und den Schalter unten. Viele Notebooks liefern selbst dann keine; der Abschnitt bleibt ausgeblendet, wenn es nichts anzuzeigen gibt.",
  "Les vitesses des ventilateurs se trouvent sur la puce de contrôle de la carte mère ; elles exigent donc le pilote de capteurs et l'option ci-dessous. Beaucoup de portables n'en exposent aucune, même ainsi ; la section reste masquée s'il n'y a rien à afficher.",
  "Le velocità delle ventole si trovano sul chip di controllo della scheda madre, quindi richiedono il driver dei sensori e l'opzione qui sotto. Molti portatili non le espongono nemmeno così; la sezione resta nascosta se non c'è nulla da mostrare."),
"Fans": ("Ventilátory", "Ventiladores", "Lüfter", "Ventilateurs", "Ventole"),
"FANS (RPM)": ("VENTILÁTORY (OT/MIN)", "VENTILADORES (RPM)", "LÜFTER (U/MIN)", "VENTILATEURS (TR/MIN)", "VENTOLE (GIRI/MIN)"),
"Fixed top of the scale (percent).": ("Pevné maximum stupnice (v procentech).", "Máximo fijo de la escala (porcentaje).", "Fester Höchstwert der Skala (Prozent).", "Maximum fixe de l'échelle (pourcentage).", "Massimo fisso della scala (percentuale)."),
"Fixed top of the scale, in the unit chosen on the Network page.": (
  "Pevné maximum stupnice, v jednotce zvolené na stránce Síť a IP.", "Máximo fijo de la escala, en la unidad elegida en la página Red e IP.",
  "Fester Höchstwert der Skala, in der auf der Seite Netzwerk & IP gewählten Einheit.", "Maximum fixe de l'échelle, dans l'unité choisie sur la page Réseau et IP.",
  "Massimo fisso della scala, nell'unità scelta nella pagina Rete e IP."),
"Float above other windows. Unchecked = an ordinary window other apps can cover.": (
  "Zůstane nad ostatními okny. Nezaškrtnuto = běžné okno, které jiné aplikace mohou překrýt.",
  "Flota sobre las demás ventanas. Desmarcado = una ventana normal que otras aplicaciones pueden tapar.",
  "Bleibt über anderen Fenstern. Aus = ein normales Fenster, das andere Programme verdecken können.",
  "Reste au-dessus des autres fenêtres. Décoché = une fenêtre ordinaire que d'autres applications peuvent recouvrir.",
  "Resta sopra le altre finestre. Non spuntato = una finestra normale che altre app possono coprire."),
"Follow system": ("Podle systému", "Según el sistema", "Wie System", "Selon le système", "Come il sistema"),
"Follow system tracks the Windows app theme, including when you switch it.": (
  "Podle systému sleduje motiv aplikací Windows, i když ho přepnete.",
  "Según el sistema sigue el tema de aplicaciones de Windows, también cuando lo cambias.",
  "„Wie System“ folgt dem App-Design von Windows, auch beim Umschalten.",
  "Selon le système suit le thème des applications Windows, y compris quand vous le changez.",
  "Come il sistema segue il tema delle app di Windows, anche quando lo cambi."),
"Follow system uses the Windows display language when LoadView has it, and English otherwise.": (
  "Podle systému použije jazyk zobrazení Windows, pokud ho LoadView umí, jinak angličtinu.",
  "Según el sistema usa el idioma de Windows si LoadView lo tiene y, si no, inglés.",
  "„Wie System“ nutzt die Anzeigesprache von Windows, wenn LoadView sie kennt, sonst Englisch.",
  "Selon le système utilise la langue d'affichage de Windows si LoadView la connaît, sinon l'anglais.",
  "Come il sistema usa la lingua di Windows se LoadView la conosce, altrimenti l'inglese."),
"GPU graph": ("Graf GPU", "Gráfico de GPU", "GPU-Diagramm", "Graphique GPU", "Grafico GPU"),
"Graph height (px)": ("Výška grafů (px)", "Altura de gráficos (px)", "Diagrammhöhe (px)", "Hauteur graphiques (px)", "Altezza grafici (px)"),
"Graphs": ("Grafy", "Gráficos", "Diagramme", "Graphiques", "Grafici"),
"Height of each drive row, including its usage bar.": (
  "Výška řádku každé jednotky včetně ukazatele zaplnění.", "Altura de cada fila de unidad, incluida su barra de uso.",
  "Höhe jeder Laufwerkszeile samt Belegungsbalken.", "Hauteur de chaque ligne de lecteur, barre d'occupation comprise.",
  "Altezza di ogni riga unità, barra di utilizzo compresa."),
"Height of each tile; the width follows so they stay roughly square. Shared with Fans.": (
  "Výška každé dlaždice; šířka se přizpůsobí, aby zůstaly zhruba čtvercové. Společné se stránkou Ventilátory.",
  "Altura de cada mosaico; el ancho se ajusta para que sigan siendo casi cuadrados. Compartido con Ventiladores.",
  "Höhe jeder Kachel; die Breite folgt, damit sie etwa quadratisch bleiben. Gilt auch für Lüfter.",
  "Hauteur de chaque tuile ; la largeur suit pour qu'elles restent à peu près carrées. Partagé avec Ventilateurs.",
  "Altezza di ogni riquadro; la larghezza segue perché restino quasi quadrati. Condiviso con Ventole."),
"Height of every metric graph. (This used to sit under Layout, which is why it was hard to find.)": (
  "Výška všech grafů.", "Altura de todos los gráficos.", "Höhe aller Diagramme.", "Hauteur de tous les graphiques.", "Altezza di tutti i grafici."),
"Highlight when hot": ("Zvýraznit při přehřátí", "Resaltar si está caliente", "Hervorheben, wenn heiß", "Signaler si chaud", "Evidenzia se caldo"),
"How often every graph and readout updates. Lower costs more CPU.": (
  "Jak často se aktualizují všechny grafy a hodnoty. Nižší hodnota stojí víc CPU.",
  "Con qué frecuencia se actualizan gráficos y lecturas. Menos tiempo consume más CPU.",
  "Wie oft Diagramme und Werte aktualisiert werden. Niedriger kostet mehr CPU.",
  "Fréquence de mise à jour des graphiques et valeurs. Plus bas coûte plus de CPU.",
  "Ogni quanto si aggiornano grafici e valori. Più basso consuma più CPU."),
"How often the local IP is re-read. Cheap: no network traffic.": (
  "Jak často se znovu načte místní IP. Levné: žádný síťový provoz.", "Con qué frecuencia se vuelve a leer la IP local. Barato: sin tráfico de red.",
  "Wie oft die lokale IP neu gelesen wird. Günstig: kein Netzwerkverkehr.", "Fréquence de relecture de l'IP locale. Peu coûteux : aucun trafic réseau.",
  "Ogni quanto si rilegge l'IP locale. Costo minimo: nessun traffico di rete."),
"How often the public IP is looked up. \"Refresh WAN now\" in the menu does it on demand.": (
  "Jak často se zjišťuje veřejná IP. Položka „Obnovit WAN teď“ v menu to udělá na požádání.",
  "Con qué frecuencia se consulta la IP pública. «Actualizar WAN ahora» en el menú lo hace al momento.",
  "Wie oft die öffentliche IP abgefragt wird. „WAN jetzt aktualisieren“ im Menü erledigt es sofort.",
  "Fréquence de recherche de l'IP publique. « Actualiser le WAN » dans le menu le fait à la demande.",
  "Ogni quanto si rileva l'IP pubblico. «Aggiorna WAN ora» nel menu lo fa su richiesta."),
"How see-through the overlay is.": ("Jak moc je panel průhledný.", "Cuánto se transparenta el panel.", "Wie durchsichtig das Overlay ist.", "Degré de transparence du panneau.", "Quanto è trasparente il pannello."),
"IP addresses": ("IP adresy", "Direcciones IP", "IP-Adressen", "Adresses IP", "Indirizzi IP"),
"Keep the current configuration as your own defaults, or go back to them.": (
  "Uložte současné nastavení jako vlastní výchozí, nebo se k němu vraťte.",
  "Guarda la configuración actual como tus valores predeterminados o vuelve a ellos.",
  "Aktuelle Einstellungen als eigene Standardwerte speichern oder zu ihnen zurückkehren.",
  "Enregistrez la configuration actuelle comme vos valeurs par défaut, ou revenez-y.",
  "Salva la configurazione attuale come tuoi valori predefiniti, o torna a quelli."),
"Label bold": ("Tučné popisky", "Etiqueta en negrita", "Beschriftung fett", "Libellé en gras", "Etichetta grassetto"),
"Label size (pt)": ("Velikost popisku (pt)", "Tamaño de etiqueta (pt)", "Beschriftungsgröße (pt)", "Taille du libellé (pt)", "Dim. etichetta (pt)"),
"LAN refresh (s)": ("Obnova LAN (s)", "Refresco LAN (s)", "LAN-Aktualisierung (s)", "Actualisation LAN (s)", "Aggiornam. LAN (s)"),
"Language": ("Jazyk", "Idioma", "Sprache", "Langue", "Lingua"),
"Left": ("Vlevo", "Izquierda", "Links", "Gauche", "Sinistra"),
"Lets the reader probe the motherboard and its controller chip, which is what exposes fan speeds and chipset temperatures. Needs the sensor driver from the Temperatures page. Separate switch because this probes more of your hardware than a CPU temperature does.": (
  "Dovolí čtecí komponentě prozkoumat základní desku a její řídicí čip, které vystavují otáčky ventilátorů a teploty čipsetu. Vyžaduje ovladač senzorů ze stránky Teploty. Samostatný přepínač, protože zkoumá víc hardwaru než teplota CPU.",
  "Permite al lector sondear la placa base y su chip controlador, que es lo que expone las velocidades de los ventiladores y las temperaturas del chipset. Requiere el controlador de sensores de la página Temperaturas. Es un interruptor aparte porque sondea más hardware que la temperatura de la CPU.",
  "Lässt den Leser das Mainboard und seinen Controller-Chip abfragen, die Lüfterdrehzahlen und Chipsatztemperaturen liefern. Braucht den Sensortreiber von der Seite Temperaturen. Eigener Schalter, weil dabei mehr Hardware abgefragt wird als für die CPU-Temperatur.",
  "Permet au lecteur d'interroger la carte mère et sa puce de contrôle, qui fournissent les vitesses des ventilateurs et les températures du chipset. Nécessite le pilote de capteurs de la page Températures. Option séparée car elle sonde davantage de matériel que la température du CPU.",
  "Consente al lettore di interrogare la scheda madre e il suo chip di controllo, che forniscono velocità delle ventole e temperature del chipset. Richiede il driver dei sensori della pagina Temperature. Opzione separata perché interroga più hardware della temperatura della CPU."),
"Light": ("Světlý", "Claro", "Hell", "Clair", "Chiaro"),
"Loads your saved defaults, or the built-in ones if you never saved any.": (
  "Načte vaše uložené výchozí nastavení, nebo vestavěné, pokud jste žádné neuložili.",
  "Carga tus valores predeterminados guardados, o los de fábrica si nunca guardaste ninguno.",
  "Lädt Ihre gespeicherten Standardwerte oder die eingebauten, falls Sie nie welche gespeichert haben.",
  "Charge vos valeurs par défaut enregistrées, ou celles d'origine si vous n'en avez jamais enregistré.",
  "Carica i tuoi valori predefiniti salvati, o quelli di fabbrica se non ne hai mai salvati."),
"LoadView has been updated, so the accurate CPU temperature needs its one-time setup again (the reader that runs with system rights has to be refreshed).": (
  "LoadView byl aktualizován, takže přesná teplota CPU potřebuje znovu jednorázové nastavení (čtecí komponenta, která běží se systémovými právy, se musí obnovit).",
  "LoadView se ha actualizado, así que la temperatura precisa de la CPU necesita de nuevo su configuración única (hay que renovar el lector que se ejecuta con permisos de sistema).",
  "LoadView wurde aktualisiert, daher braucht die genaue CPU-Temperatur ihre einmalige Einrichtung erneut (der Leser, der mit Systemrechten läuft, muss erneuert werden).",
  "LoadView a été mis à jour : la température CPU précise doit refaire sa configuration unique (le lecteur qui s'exécute avec les droits système doit être renouvelé).",
  "LoadView è stato aggiornato, quindi la temperatura CPU precisa richiede di nuovo la configurazione una tantum (il lettore che gira con i diritti di sistema va rinnovato)."),
"LoadView Settings": ("Nastavení LoadView", "Configuración de LoadView", "LoadView-Einstellungen", "Paramètres de LoadView", "Impostazioni di LoadView"),
"LoadView — accurate CPU temperature": ("LoadView — přesná teplota CPU", "LoadView — temperatura de CPU precisa", "LoadView — genaue CPU-Temperatur", "LoadView — température CPU précise", "LoadView — temperatura CPU precisa"),
"Lock": ("Zamknout", "Bloquear", "Sperren", "Verrouiller", "Blocca"),
"Lock position": ("Zamknout pozici", "Bloquear posición", "Position sperren", "Verrouiller position", "Blocca posizione"),
"Log to %APPDATA%\\LoadView\\loadview.log. Off by default; the file self-truncates.": (
  "Zapisuje do %APPDATA%\\LoadView\\loadview.log. Ve výchozím stavu vypnuto; soubor se sám zkracuje.",
  "Escribe en %APPDATA%\\LoadView\\loadview.log. Desactivado por defecto; el archivo se recorta solo.",
  "Schreibt nach %APPDATA%\\LoadView\\loadview.log. Standardmäßig aus; die Datei kürzt sich selbst.",
  "Écrit dans %APPDATA%\\LoadView\\loadview.log. Désactivé par défaut ; le fichier se tronque tout seul.",
  "Scrive in %APPDATA%\\LoadView\\loadview.log. Disattivato di default; il file si accorcia da solo."),
"Look up your public IP over HTTPS (api.ipify.org). Off = no IP lookups at all.": (
  "Zjistí vaši veřejnou IP přes HTTPS (api.ipify.org). Vypnuto = žádné zjišťování IP.",
  "Consulta tu IP pública por HTTPS (api.ipify.org). Desactivado = ninguna consulta de IP.",
  "Ermittelt Ihre öffentliche IP per HTTPS (api.ipify.org). Aus = keinerlei IP-Abfragen.",
  "Récupère votre IP publique en HTTPS (api.ipify.org). Désactivé = aucune recherche d'IP.",
  "Rileva il tuo IP pubblico via HTTPS (api.ipify.org). Disattivato = nessuna ricerca dell'IP."),
"MB/s  (bytes)": ("MB/s  (bajty)", "MB/s  (bytes)", "MB/s  (Bytes)", "MB/s  (octets)", "MB/s  (byte)"),
"Mbps  (bits)": ("Mbps  (bity)", "Mbps  (bits)", "Mbps  (Bits)", "Mbps  (bits)", "Mbps  (bit)"),
"MEM": ("PAMĚŤ", "MEM", "RAM", "MÉM", "MEM"),
"MEM graph": ("Graf paměti", "Gráfico de memoria", "RAM-Diagramm", "Graphique mémoire", "Grafico memoria"),
"Metrics refresh (ms)": ("Obnova měření (ms)", "Refresco (ms)", "Messintervall (ms)", "Rafraîchissement (ms)", "Aggiornamento (ms)"),
"Move the selected section down": ("Posunout vybranou sekci dolů", "Bajar la sección seleccionada", "Ausgewählten Abschnitt nach unten", "Descendre la section sélectionnée", "Sposta giù la sezione selezionata"),
"Move the selected section up": ("Posunout vybranou sekci nahoru", "Subir la sección seleccionada", "Ausgewählten Abschnitt nach oben", "Monter la section sélectionnée", "Sposta su la sezione selezionata"),
"Move the selected tile left": ("Posunout vybranou dlaždici doleva", "Mover el mosaico seleccionado a la izquierda", "Ausgewählte Kachel nach links", "Déplacer la tuile sélectionnée à gauche", "Sposta a sinistra il riquadro selezionato"),
"Move the selected tile right": ("Posunout vybranou dlaždici doprava", "Mover el mosaico seleccionado a la derecha", "Ausgewählte Kachel nach rechts", "Déplacer la tuile sélectionnée à droite", "Sposta a destra il riquadro selezionato"),
"NET": ("SÍŤ", "RED", "NETZ", "RÉSEAU", "RETE"),
"NET graph": ("Graf sítě", "Gráfico de red", "Netz-Diagramm", "Graphique réseau", "Grafico rete"),
"Net totals": ("Přenesená data", "Totales de red", "Netz-Summen", "Totaux réseau", "Totali di rete"),
"Network": ("Síť", "Red", "Netzwerk", "Réseau", "Rete"),
"Network & IP": ("Síť a IP", "Red e IP", "Netzwerk & IP", "Réseau et IP", "Rete e IP"),
"No fan speeds are readable right now.": ("Momentálně nejdou přečíst žádné otáčky ventilátorů.", "Ahora mismo no se puede leer ninguna velocidad de ventilador.", "Derzeit sind keine Lüfterdrehzahlen lesbar.", "Aucune vitesse de ventilateur n'est lisible pour l'instant.", "Al momento non è leggibile alcuna velocità delle ventole."),
"No temperature sensors are readable right now.": ("Momentálně nejde přečíst žádný teplotní senzor.", "Ahora mismo no se puede leer ningún sensor de temperatura.", "Derzeit sind keine Temperatursensoren lesbar.", "Aucun capteur de température n'est lisible pour l'instant.", "Al momento non è leggibile alcun sensore di temperatura."),
"Off": ("Vypnuto", "Desactivado", "Aus", "Désactivé", "Disattivato"),
"One setting for every monitor layout and resolution.": (
  "Jedno nastavení pro všechna uspořádání monitorů a rozlišení.", "Un único ajuste para todas las disposiciones de monitores y resoluciones.",
  "Eine Einstellung für alle Monitoranordnungen und Auflösungen.", "Un seul réglage pour toutes les dispositions d'écrans et résolutions.",
  "Un'unica impostazione per tutte le disposizioni dei monitor e le risoluzioni."),
"Opacity": ("Neprůhlednost", "Opacidad", "Deckkraft", "Opacité", "Opacità"),
"Overall width of the overlay panel.": ("Celková šířka panelu.", "Ancho total del panel.", "Gesamtbreite des Overlays.", "Largeur totale du panneau.", "Larghezza totale del pannello."),
"Read chipset + fan sensors": ("Číst čipset a ventilátory", "Leer chipset y ventiladores", "Chipsatz & Lüfter lesen", "Lire chipset et ventilos", "Leggi chipset e ventole"),
"Reading size (pt)": ("Velikost hodnot (pt)", "Tamaño de lectura (pt)", "Wertgröße (pt)", "Taille des valeurs (pt)", "Dim. valori (pt)"),
"Reads the true CPU core temperature. On first enable it installs the free, signed PawnIO driver (one administrator prompt) and works even with Windows Memory Integrity on. After that it starts silently — no more prompts. Off = no driver.": (
  "Čte skutečnou teplotu jader CPU. Při prvním zapnutí nainstaluje bezplatný podepsaný ovladač PawnIO (jeden dotaz na správce) a funguje i se zapnutou integritou paměti Windows. Pak už se spouští potichu, bez dalších dotazů. Vypnuto = bez ovladače.",
  "Lee la temperatura real de los núcleos de la CPU. La primera vez instala el controlador PawnIO, gratuito y firmado (una solicitud de administrador), y funciona incluso con la Integridad de memoria de Windows activada. Después se inicia sin preguntar. Desactivado = sin controlador.",
  "Liest die echte Kerntemperatur der CPU. Beim ersten Einschalten wird der kostenlose, signierte PawnIO-Treiber installiert (eine Administratorabfrage); funktioniert auch mit aktivierter Speicher-Integrität. Danach startet er still, ohne weitere Abfragen. Aus = kein Treiber.",
  "Lit la vraie température des cœurs du CPU. À la première activation, installe le pilote PawnIO, gratuit et signé (une demande administrateur), et fonctionne même avec l'intégrité de la mémoire de Windows activée. Ensuite il démarre en silence, sans autre demande. Désactivé = aucun pilote.",
  "Legge la vera temperatura dei core della CPU. Alla prima attivazione installa il driver PawnIO, gratuito e firmato (una richiesta di amministratore), e funziona anche con l'Integrità della memoria di Windows attiva. Poi parte in silenzio, senza altre richieste. Disattivato = nessun driver."),
"red alert": ("výstraha", "alerta", "Alarm", "alerte", "allarme"),
"Refresh WAN now": ("Obnovit WAN teď", "Actualizar WAN ahora", "WAN jetzt aktualisieren", "Actualiser le WAN", "Aggiorna WAN ora"),
"Reserve screen space": ("Rezervovat místo na obrazovce", "Reservar espacio en pantalla", "Bildschirmbereich reservieren", "Réserver l'espace à l'écran", "Riserva spazio sullo schermo"),
"Reset position": ("Obnovit pozici", "Restablecer posición", "Position zurücksetzen", "Réinitialiser la position", "Reimposta posizione"),
"Reset to defaults": ("Obnovit výchozí", "Restablecer valores", "Standardwerte laden", "Rétablir par défaut", "Ripristina predefiniti"),
"Right": ("Vpravo", "Derecha", "Rechts", "Droite", "Destra"),
"Row height (px)": ("Výška řádku (px)", "Altura de fila (px)", "Zeilenhöhe (px)", "Hauteur de ligne (px)", "Altezza riga (px)"),
"Same as the interface": ("Stejně jako rozhraní", "Igual que la interfaz", "Wie die Oberfläche", "Comme l'interface", "Come l'interfaccia"),
"Save current as defaults": ("Uložit jako výchozí", "Guardar como predeterminado", "Als Standard speichern", "Enregistrer par défaut", "Salva come predefinito"),
"Saved the current settings as the defaults.": (
  "Současné nastavení bylo uloženo jako výchozí.", "La configuración actual se guardó como predeterminada.",
  "Die aktuellen Einstellungen wurden als Standard gespeichert.", "Les paramètres actuels ont été enregistrés par défaut.",
  "Le impostazioni attuali sono state salvate come predefinite."),
"scale": ("stupnice", "escala", "Skala", "échelle", "scala"),
"Scale the graph to the highest recent value instead of a fixed maximum.": (
  "Přizpůsobí stupnici nejvyšší nedávné hodnotě místo pevného maxima.", "Ajusta la escala al valor reciente más alto en lugar de a un máximo fijo.",
  "Skaliert auf den höchsten jüngsten Wert statt auf ein festes Maximum.", "Adapte l'échelle à la plus haute valeur récente au lieu d'un maximum fixe.",
  "Adatta la scala al valore recente più alto invece che a un massimo fisso."),
"Sections": ("Sekce", "Secciones", "Abschnitte", "Sections", "Sezioni"),
"Set it up now?": ("Nastavit to teď?", "¿Configurarlo ahora?", "Jetzt einrichten?", "Le configurer maintenant ?", "Configurarlo ora?"),
"Settings...": ("Nastavení...", "Configuración...", "Einstellungen...", "Paramètres...", "Impostazioni..."),
"Shared with the Fans page, so both sections match.": (
  "Společné se stránkou Ventilátory, aby obě sekce vypadaly stejně.", "Compartido con la página Ventiladores, para que ambas secciones coincidan.",
  "Gilt auch für die Seite Lüfter, damit beide Abschnitte gleich aussehen.", "Partagé avec la page Ventilateurs, pour que les deux sections s'accordent.",
  "Condiviso con la pagina Ventole, così le due sezioni coincidono."),
"Show / Hide": ("Zobrazit / skrýt", "Mostrar / ocultar", "Anzeigen / ausblenden", "Afficher / masquer", "Mostra / nascondi"),
"Show country": ("Zobrazit zemi", "Mostrar país", "Land anzeigen", "Afficher le pays", "Mostra paese"),
"Show flag": ("Zobrazit vlajku", "Mostrar bandera", "Flagge anzeigen", "Afficher le drapeau", "Mostra bandiera"),
"Show HH:mm:ss instead of HH:mm.": ("Zobrazit HH:mm:ss místo HH:mm.", "Mostrar HH:mm:ss en lugar de HH:mm.", "HH:mm:ss statt HH:mm anzeigen.", "Afficher HH:mm:ss au lieu de HH:mm.", "Mostra HH:mm:ss invece di HH:mm."),
"Show public (WAN) IP": ("Zobrazit veřejnou IP", "Mostrar IP pública", "Öffentliche IP zeigen", "Afficher l'IP publique", "Mostra IP pubblico"),
"Show seconds": ("Zobrazit sekundy", "Mostrar segundos", "Sekunden anzeigen", "Afficher les secondes", "Mostra secondi"),
"Show the country of your public IP beneath it (one extra online lookup, ipwho.is).": (
  "Zobrazí pod veřejnou IP její zemi (jeden dotaz navíc, ipwho.is).", "Muestra debajo el país de tu IP pública (una consulta en línea más, ipwho.is).",
  "Zeigt darunter das Land Ihrer öffentlichen IP (eine zusätzliche Online-Abfrage, ipwho.is).", "Affiche dessous le pays de votre IP publique (une requête en ligne de plus, ipwho.is).",
  "Mostra sotto il paese del tuo IP pubblico (una richiesta online in più, ipwho.is)."),
"Show the country's flag next to it (downloads a small image from flagcdn.com once).": (
  "Zobrazí vedle ní vlajku země (jednou stáhne malý obrázek z flagcdn.com).", "Muestra al lado la bandera del país (descarga una vez una imagen pequeña de flagcdn.com).",
  "Zeigt daneben die Landesflagge (lädt einmalig ein kleines Bild von flagcdn.com).", "Affiche à côté le drapeau du pays (télécharge une fois une petite image depuis flagcdn.com).",
  "Mostra accanto la bandiera del paese (scarica una volta una piccola immagine da flagcdn.com)."),
"Side": ("Strana", "Lado", "Seite", "Côté", "Lato"),
"Size (pt)": ("Velikost (pt)", "Tamaño (pt)", "Größe (pt)", "Taille (pt)", "Dimensione (pt)"),
"Start with Windows": ("Spouštět s Windows", "Iniciar con Windows", "Mit Windows starten", "Lancer avec Windows", "Avvia con Windows"),
"Stop the overlay being dragged. \"Reset position\" in the menu still works.": (
  "Panel nepůjde přetáhnout. Položka „Obnovit pozici“ v menu funguje dál.",
  "Impide arrastrar el panel. «Restablecer posición» del menú sigue funcionando.",
  "Verhindert das Verschieben des Overlays. „Position zurücksetzen“ im Menü funktioniert weiterhin.",
  "Empêche de déplacer le panneau. « Réinitialiser la position » du menu fonctionne toujours.",
  "Impedisce di trascinare il pannello. «Reimposta posizione» nel menu funziona comunque."),
"Temperatures": ("Teploty", "Temperaturas", "Temperaturen", "Températures", "Temperature"),
"TEMPERATURES": ("TEPLOTY", "TEMPERATURAS", "TEMPERATUREN", "TEMPÉRATURES", "TEMPERATURE"),
"Text size (pt)": ("Velikost textu (pt)", "Tamaño de texto (pt)", "Textgröße (pt)", "Taille du texte (pt)", "Dimensione testo (pt)"),
"Text size of the big clock.": ("Velikost textu velkých hodin.", "Tamaño del texto del reloj grande.", "Textgröße der großen Uhr.", "Taille du texte de la grande horloge.", "Dimensione del testo dell'orologio grande."),
"Text size of the date line.": ("Velikost textu řádku s datem.", "Tamaño del texto de la línea de fecha.", "Textgröße der Datumszeile.", "Taille du texte de la ligne de date.", "Dimensione del testo della riga della data."),
"Text size of the drive labels.": ("Velikost textu popisků jednotek.", "Tamaño del texto de las etiquetas de unidad.", "Textgröße der Laufwerksbezeichnungen.", "Taille du texte des libellés des lecteurs.", "Dimensione del testo delle etichette delle unità."),
"Text size of the LAN / WAN lines.": ("Velikost textu řádků LAN / WAN.", "Tamaño del texto de las líneas LAN / WAN.", "Textgröße der LAN-/WAN-Zeilen.", "Taille du texte des lignes LAN / WAN.", "Dimensione del testo delle righe LAN / WAN."),
"Text size of the readings. Shared with Fans.": ("Velikost textu hodnot. Společné se stránkou Ventilátory.", "Tamaño del texto de las lecturas. Compartido con Ventiladores.", "Textgröße der Werte. Gilt auch für Lüfter.", "Taille du texte des valeurs. Partagé avec Ventilateurs.", "Dimensione del testo dei valori. Condiviso con Ventole."),
"Text size of the session download/upload totals.": ("Velikost textu součtů stahování/odesílání za relaci.", "Tamaño del texto de los totales de descarga/subida de la sesión.", "Textgröße der Download-/Upload-Summen der Sitzung.", "Taille du texte des totaux de téléchargement/envoi de la session.", "Dimensione del testo dei totali di download/upload della sessione."),
"Text size of the tile labels. Shared with Fans.": ("Velikost textu popisků dlaždic. Společné se stránkou Ventilátory.", "Tamaño del texto de las etiquetas de los mosaicos. Compartido con Ventiladores.", "Textgröße der Kachelbeschriftungen. Gilt auch für Lüfter.", "Taille du texte des libellés des tuiles. Partagé avec Ventilateurs.", "Dimensione del testo delle etichette dei riquadri. Condiviso con Ventole."),
"Text size of the weekday line.": ("Velikost textu řádku se dnem v týdnu.", "Tamaño del texto de la línea del día de la semana.", "Textgröße der Wochentagszeile.", "Taille du texte de la ligne du jour.", "Dimensione del testo della riga del giorno."),
"The graph goes red at or above this value.": ("Graf zčervená od této hodnoty výš.", "El gráfico se vuelve rojo a partir de este valor.", "Das Diagramm wird ab diesem Wert rot.", "Le graphique passe au rouge à partir de cette valeur.", "Il grafico diventa rosso da questo valore in su."),
"The language of the weekday name. The date itself is always shown as dd.MM.yyyy.": (
  "Jazyk názvu dne v týdnu. Samotné datum se vždy zobrazuje jako dd.MM.yyyy.", "Idioma del nombre del día. La fecha en sí se muestra siempre como dd.MM.yyyy.",
  "Sprache des Wochentagsnamens. Das Datum selbst erscheint immer als dd.MM.yyyy.", "Langue du nom du jour. La date elle-même s'affiche toujours au format dd.MM.yyyy.",
  "Lingua del nome del giorno. La data è sempre mostrata come dd.MM.yyyy."),
"The NET graph's two colours are on the Graphs page, with its scale.": (
  "Dvě barvy grafu sítě jsou na stránce Grafy, spolu s jeho stupnicí.", "Los dos colores del gráfico de red están en la página Gráficos, con su escala.",
  "Die zwei Farben des Netz-Diagramms stehen auf der Seite Diagramme, bei seiner Skala.", "Les deux couleurs du graphique réseau sont sur la page Graphiques, avec son échelle.",
  "I due colori del grafico rete sono nella pagina Grafici, con la sua scala."),
"Theme": ("Motiv", "Tema", "Design", "Thème", "Tema"),
"Tile and text sizes are shared with the Temperatures page.": (
  "Velikost dlaždic a textu je společná se stránkou Teploty.", "Los tamaños de mosaico y texto se comparten con la página Temperaturas.",
  "Kachel- und Textgrößen gelten auch für die Seite Temperaturen.", "Les tailles des tuiles et du texte sont partagées avec la page Températures.",
  "Le dimensioni di riquadri e testo sono condivise con la pagina Temperature."),
"Tile appearance": ("Vzhled dlaždic", "Aspecto de los mosaicos", "Kachel-Darstellung", "Apparence des tuiles", "Aspetto dei riquadri"),
"Tile size (px)": ("Velikost dlaždice (px)", "Tamaño de mosaico (px)", "Kachelgröße (px)", "Taille des tuiles (px)", "Dim. riquadro (px)"),
"Tiles": ("Dlaždice", "Mosaicos", "Kacheln", "Tuiles", "Riquadri"),
"Tiles per row": ("Dlaždic na řádek", "Mosaicos por fila", "Kacheln pro Zeile", "Tuiles par ligne", "Riquadri per riga"),
"To show the real CPU temperature, LoadView needs two things: the small hardware-sensor driver PawnIO (free, open-source, digitally signed) and a reader that runs with system rights — the CPU's temperature register cannot be read without them.": (
  "K zobrazení skutečné teploty CPU potřebuje LoadView dvě věci: malý ovladač hardwarových senzorů PawnIO (zdarma, open source, digitálně podepsaný) a čtecí komponentu, která běží se systémovými právy — bez nich nejde registr teploty CPU přečíst.",
  "Para mostrar la temperatura real de la CPU, LoadView necesita dos cosas: el pequeño controlador de sensores PawnIO (gratuito, de código abierto y firmado digitalmente) y un lector que se ejecute con permisos de sistema; sin ellos no se puede leer el registro de temperatura de la CPU.",
  "Um die echte CPU-Temperatur anzuzeigen, braucht LoadView zwei Dinge: den kleinen Hardwaresensor-Treiber PawnIO (kostenlos, quelloffen, digital signiert) und einen Leser, der mit Systemrechten läuft — ohne sie lässt sich das Temperaturregister der CPU nicht auslesen.",
  "Pour afficher la vraie température du CPU, LoadView a besoin de deux choses : le petit pilote de capteurs matériels PawnIO (gratuit, open source, signé numériquement) et un lecteur qui s'exécute avec les droits système — sans eux, le registre de température du CPU est illisible.",
  "Per mostrare la vera temperatura della CPU, LoadView ha bisogno di due cose: il piccolo driver dei sensori hardware PawnIO (gratuito, open source, firmato digitalmente) e un lettore che giri con i diritti di sistema — senza di essi il registro della temperatura della CPU non si può leggere."),
"Total": ("Celkem", "Total", "Gesamt", "Total", "Totale"),
"Totals text size (pt)": ("Velikost součtů (pt)", "Tamaño de totales (pt)", "Größe der Summen (pt)", "Taille des totaux (pt)", "Dim. totali (pt)"),
"Turn a disk reading red from this temperature upwards. Drives run cooler than chips and mind heat more, so this belongs well below the CPU figure.": (
  "Údaj disku zčervená od této teploty výš. Disky běží chladněji než čipy a teplo jim vadí víc, takže sem patří hodnota výrazně nižší než u CPU.",
  "El valor del disco se vuelve rojo a partir de esta temperatura. Los discos funcionan más fríos que los chips y el calor les afecta más, así que debe estar muy por debajo de la cifra de la CPU.",
  "Ein Laufwerkswert wird ab dieser Temperatur rot. Laufwerke laufen kühler als Chips und vertragen Wärme schlechter, daher gehört hier ein Wert deutlich unter dem der CPU hin.",
  "La valeur d'un disque passe au rouge à partir de cette température. Les disques chauffent moins que les puces et supportent moins la chaleur : ce seuil doit être bien inférieur à celui du CPU.",
  "Il valore di un disco diventa rosso da questa temperatura in su. I dischi lavorano più freschi dei chip e soffrono di più il calore, quindi questo valore va ben sotto quello della CPU."),
"Turn chipset and any other driver-provided reading red from this temperature upwards.": (
  "Údaj čipsetu a ostatních senzorů z ovladače zčervená od této teploty výš.", "El chipset y cualquier otro valor del controlador se vuelven rojos a partir de esta temperatura.",
  "Chipsatz und alle anderen Werte vom Treiber werden ab dieser Temperatur rot.", "Le chipset et toute autre valeur fournie par le pilote passent au rouge à partir de cette température.",
  "Il chipset e ogni altro valore fornito dal driver diventano rossi da questa temperatura in su."),
"Turn on the sensor driver under Temperatures, or this has nothing to read.": (
  "Zapněte ovladač senzorů na stránce Teploty, jinak nebude co číst.", "Activa el controlador de sensores en Temperaturas o no habrá nada que leer.",
  "Schalten Sie den Sensortreiber unter Temperaturen ein, sonst gibt es nichts zu lesen.", "Activez le pilote de capteurs dans Températures, sinon il n'y a rien à lire.",
  "Attiva il driver dei sensori in Temperature, altrimenti non c'è nulla da leggere."),
"Turn the CPU reading red from this temperature upwards.": ("Údaj CPU zčervená od této teploty výš.", "El valor de la CPU se vuelve rojo a partir de esta temperatura.", "Der CPU-Wert wird ab dieser Temperatur rot.", "La valeur du CPU passe au rouge à partir de cette température.", "Il valore della CPU diventa rosso da questa temperatura in su."),
"Turn the GPU reading red from this temperature upwards.": ("Údaj GPU zčervená od této teploty výš.", "El valor de la GPU se vuelve rojo a partir de esta temperatura.", "Der GPU-Wert wird ab dieser Temperatur rot.", "La valeur du GPU passe au rouge à partir de cette température.", "Il valore della GPU diventa rosso da questa temperatura in su."),
"Turn the graph red from this value upwards.": ("Graf zčervená od této hodnoty výš.", "El gráfico se vuelve rojo a partir de este valor.", "Das Diagramm wird ab diesem Wert rot.", "Le graphique passe au rouge à partir de cette valeur.", "Il grafico diventa rosso da questo valore in su."),
"Unit used for every temperature LoadView shows.": ("Jednotka všech teplot, které LoadView zobrazuje.", "Unidad de todas las temperaturas que muestra LoadView.", "Einheit aller Temperaturen, die LoadView anzeigt.", "Unité de toutes les températures affichées par LoadView.", "Unità di tutte le temperature mostrate da LoadView."),
"Units": ("Jednotka", "Unidad de medida", "Einheiten", "Unités", "Unità di misura"),
"Unticked, each monitor layout and resolution remembers its own choice, just as it remembers its own window position.": (
  "Nezaškrtnuto: každé uspořádání monitorů a rozlišení si pamatuje vlastní volbu, stejně jako vlastní pozici okna.",
  "Desmarcado, cada disposición de monitores y resolución recuerda su propia elección, igual que recuerda su posición de ventana.",
  "Ohne Haken merkt sich jede Monitoranordnung und Auflösung ihre eigene Wahl, wie sie sich auch die Fensterposition merkt.",
  "Décoché, chaque disposition d'écrans et résolution garde son propre choix, comme elle garde sa position de fenêtre.",
  "Non spuntato, ogni disposizione dei monitor e risoluzione ricorda la propria scelta, come ricorda la posizione della finestra."),
"Upload series colour.": ("Barva křivky odesílání.", "Color de la serie de subida.", "Farbe der Upload-Kurve.", "Couleur de la courbe d'envoi.", "Colore della serie di upload."),
"Use on every display setup": ("Použít všude", "Aplicar en todas partes", "Überall verwenden", "Utiliser partout", "Usa ovunque"),
"Use the sensor driver": ("Použít ovladač senzorů", "Controlador de sensores", "Sensortreiber verwenden", "Pilote de capteurs", "Usa driver sensori"),
"Version {0}": ("Verze {0}", "Versión {0}", "Version {0}", "Version {0}", "Versione {0}"),
"WAN refresh (s)": ("Obnova WAN (s)", "Refresco WAN (s)", "WAN-Aktualisierung (s)", "Actualisation WAN (s)", "Aggiornam. WAN (s)"),
"Weekday": ("Den v týdnu", "Día de la semana", "Wochentag", "Jour de la semaine", "Giorno della settimana"),
"Where fan speeds come from": ("Odkud se berou otáčky", "De dónde salen las velocidades", "Woher die Drehzahlen kommen", "D'où viennent les vitesses", "Da dove arrivano le velocità"),
"Window": ("Okno", "Ventana", "Fenster", "Fenêtre", "Finestra"),
"Window width (px)": ("Šířka okna (px)", "Ancho de ventana (px)", "Fensterbreite (px)", "Largeur fenêtre (px)", "Larghezza finestra (px)"),
"Windows regional format": ("Formát oblasti Windows", "Formato regional de Windows", "Windows-Regionalformat", "Format régional de Windows", "Formato regionale di Windows"),
"Windows will ask for administrator permission once. After that the temperature appears silently on every launch, with no further prompts, and it keeps working even if your Windows account is not an administrator. It also works with Windows Memory Integrity turned on.": (
  "Windows jednou požádá o oprávnění správce. Potom se teplota zobrazí potichu při každém spuštění, bez dalších dotazů, a funguje i tehdy, když váš účet Windows není správce. Funguje také se zapnutou integritou paměti Windows.",
  "Windows pedirá permiso de administrador una vez. Después la temperatura aparecerá sin avisos en cada inicio, y seguirá funcionando aunque tu cuenta de Windows no sea de administrador. También funciona con la Integridad de memoria de Windows activada.",
  "Windows fragt einmal nach Administratorrechten. Danach erscheint die Temperatur bei jedem Start ohne weitere Abfragen, auch wenn Ihr Windows-Konto kein Administrator ist. Es funktioniert auch mit aktivierter Speicher-Integrität.",
  "Windows demandera une fois l'autorisation administrateur. Ensuite, la température s'affichera sans demande à chaque lancement, même si votre compte Windows n'est pas administrateur. Cela fonctionne aussi avec l'intégrité de la mémoire de Windows activée.",
  "Windows chiederà una volta l'autorizzazione di amministratore. Poi la temperatura comparirà in silenzio a ogni avvio, senza altre richieste, anche se il tuo account Windows non è amministratore. Funziona anche con l'Integrità della memoria di Windows attiva."),
"Windows will ask for administrator permission once. Run it now?": (
  "Windows jednou požádá o oprávnění správce. Spustit to teď?", "Windows pedirá permiso de administrador una vez. ¿Ejecutarlo ahora?",
  "Windows fragt einmal nach Administratorrechten. Jetzt ausführen?", "Windows demandera une fois l'autorisation administrateur. Lancer maintenant ?",
  "Windows chiederà una volta l'autorizzazione di amministratore. Eseguirlo ora?"),
"Without it the CPU temperature stays blank on most laptops.": (
  "Bez něj zůstane teplota CPU na většině notebooků prázdná.", "Sin él, la temperatura de la CPU queda vacía en la mayoría de portátiles.",
  "Ohne ihn bleibt die CPU-Temperatur auf den meisten Notebooks leer.", "Sans lui, la température du CPU reste vide sur la plupart des portables.",
  "Senza di esso la temperatura della CPU resta vuota sulla maggior parte dei portatili."),
"Write debug log": ("Zapisovat ladicí log", "Registro de depuración", "Debug-Protokoll", "Journal de débogage", "Scrivi log di debug"),
"Writes defaults.ini, which \"Reset to defaults\" and a fresh start use.": (
  "Zapíše defaults.ini, které používá „Obnovit výchozí“ i první spuštění.",
  "Escribe defaults.ini, que usan «Restablecer valores» y un inicio desde cero.",
  "Schreibt defaults.ini, das „Standardwerte laden“ und ein frischer Start verwenden.",
  "Écrit defaults.ini, utilisé par « Rétablir par défaut » et par un premier démarrage.",
  "Scrive defaults.ini, usato da «Ripristina predefiniti» e da un primo avvio."),
"{0} free": ("volno {0}", "{0} libres", "{0} frei", "{0} libres", "{0} liberi"),
# ---- taskbar meter (3.2.0) ----
"Taskbar meter": ("Měřič na hlavním panelu", "Medidor en la barra de tareas", "Taskleisten-Anzeige", "Indicateur dans la barre des tâches", "Indicatore sulla barra applicazioni"),
"Taskbar": ("Hlavní panel", "Barra de tareas", "Taskleiste", "Barre des tâches", "Barra applicazioni"),
"A compact readout on the taskbar, beside the notification icons. Click it to show or hide the overlay; right-click it for the menu.": (
  "Úsporný přehled na hlavním panelu, vedle ikon oznamovací oblasti. Kliknutím zobrazíte nebo skryjete panel LoadView, pravým tlačítkem otevřete menu.",
  "Un resumen compacto en la barra de tareas, junto a los iconos del área de notificación. Haz clic para mostrar u ocultar el panel; clic derecho para el menú.",
  "Eine kompakte Anzeige in der Taskleiste, neben den Symbolen im Infobereich. Ein Klick blendet das Overlay ein oder aus, ein Rechtsklick öffnet das Menü.",
  "Un affichage compact dans la barre des tâches, à côté des icônes de la zone de notification. Un clic affiche ou masque le panneau ; un clic droit ouvre le menu.",
  "Un riepilogo compatto sulla barra delle applicazioni, accanto alle icone dell'area di notifica. Un clic mostra o nasconde il pannello; il clic destro apre il menu."),
"Show the taskbar meter": ("Zobrazit měřič", "Mostrar el medidor", "Anzeige einschalten", "Afficher l'indicateur", "Mostra l'indicatore"),
"The same switch as Taskbar meter in the right-click menu.": (
  "Stejný přepínač jako „Měřič na hlavním panelu“ v menu pravého tlačítka.",
  "El mismo interruptor que «Medidor en la barra de tareas» en el menú contextual.",
  "Derselbe Schalter wie „Taskleisten-Anzeige“ im Rechtsklickmenü.",
  "Le même interrupteur que « Indicateur dans la barre des tâches » dans le menu contextuel.",
  "Lo stesso interruttore di «Indicatore sulla barra applicazioni» nel menu del clic destro."),
"Where": ("Umístění", "Dónde", "Platzierung", "Emplacement", "Posizione"),
"In the taskbar (experimental)": ("V hlavním panelu (experimentální)", "En la barra de tareas (experimental)", "In der Taskleiste (experimentell)", "Dans la barre des tâches (expérimental)", "Nella barra applicazioni (sperimentale)"),
"Strip above the taskbar": ("Pruh nad hlavním panelem", "Franja sobre la barra de tareas", "Streifen über der Taskleiste", "Bande au-dessus de la barre des tâches", "Striscia sopra la barra applicazioni"),
"In the taskbar puts it inside the taskbar itself. The strip reserves a thin band above the taskbar, so maximized windows stop above it.": (
  "„V hlavním panelu“ ho vloží přímo do hlavního panelu. Pruh si nad hlavním panelem vyhradí tenký pás, takže maximalizovaná okna končí nad ním.",
  "«En la barra de tareas» lo coloca dentro de la propia barra. La franja reserva una banda fina sobre la barra de tareas, así que las ventanas maximizadas se detienen encima.",
  "„In der Taskleiste“ setzt sie direkt in die Taskleiste. Der Streifen reserviert ein schmales Band über der Taskleiste, sodass maximierte Fenster darüber enden.",
  "« Dans la barre des tâches » le place dans la barre elle-même. La bande réserve une fine zone au-dessus de la barre des tâches : les fenêtres agrandies s'arrêtent au-dessus.",
  "«Nella barra applicazioni» lo inserisce nella barra stessa. La striscia riserva una sottile fascia sopra la barra, così le finestre ingrandite si fermano sopra di essa."),
"Windows no longer has an official way into the taskbar. LoadView uses one that works on current Windows 10 and 11 but that an update could break; if Windows does not let the meter in, it is laid over the taskbar instead. The strip is the documented way.": (
  "Windows už nemá oficiální způsob, jak se dostat do hlavního panelu. LoadView používá postup, který na současných Windows 10 a 11 funguje, ale aktualizace ho může rozbít; když Windows měřič dovnitř nepustí, položí se přes hlavní panel. Pruh je zdokumentovaný způsob.",
  "Windows ya no tiene una forma oficial de entrar en la barra de tareas. LoadView usa una que funciona en Windows 10 y 11 actuales, pero que una actualización podría romper; si Windows no deja entrar al medidor, se coloca encima de la barra. La franja es la vía documentada.",
  "Windows bietet keinen offiziellen Weg mehr in die Taskleiste. LoadView nutzt einen, der auf aktuellem Windows 10 und 11 funktioniert, den ein Update aber brechen könnte; lässt Windows die Anzeige nicht hinein, liegt sie stattdessen über der Taskleiste. Der Streifen ist der dokumentierte Weg.",
  "Windows n'offre plus de moyen officiel d'entrer dans la barre des tâches. LoadView en utilise un qui fonctionne sur Windows 10 et 11 actuels, mais qu'une mise à jour pourrait casser ; si Windows refuse l'indicateur, il est posé par-dessus la barre. La bande est la voie documentée.",
  "Windows non offre più un modo ufficiale per entrare nella barra delle applicazioni. LoadView ne usa uno che funziona su Windows 10 e 11 attuali, ma che un aggiornamento potrebbe rompere; se Windows non lascia entrare l'indicatore, viene posato sopra la barra. La striscia è la via documentata."),
"Size of the meter's text. Too big for two rows, and it uses one.": (
  "Velikost textu měřiče. Když se nevejdou dva řádky, použije jeden.",
  "Tamaño del texto del medidor. Si no caben dos filas, usa una.",
  "Schriftgröße der Anzeige. Passen keine zwei Zeilen hinein, nutzt sie eine.",
  "Taille du texte de l'indicateur. Si deux lignes ne tiennent pas, il n'en utilise qu'une.",
  "Dimensione del testo dell'indicatore. Se due righe non entrano, ne usa una."),
"Hide the overlay window": ("Skrýt panel LoadView", "Ocultar el panel", "Overlay ausblenden", "Masquer le panneau", "Nascondi il pannello"),
"Show only the taskbar meter. A click on the meter, or Show / Hide in the tray menu, brings the overlay back.": (
  "Zobrazí jen měřič na hlavním panelu. Panel LoadView vrátí kliknutí na měřič nebo „Zobrazit / skrýt“ v menu ikony v oznamovací oblasti.",
  "Muestra solo el medidor. Un clic en el medidor, o «Mostrar / ocultar» en el menú del icono de notificación, recupera el panel.",
  "Zeigt nur die Taskleisten-Anzeige. Ein Klick darauf oder „Anzeigen / ausblenden“ im Menü des Infobereich-Symbols holt das Overlay zurück.",
  "N'affiche que l'indicateur. Un clic dessus, ou « Afficher / masquer » dans le menu de l'icône de notification, fait revenir le panneau.",
  "Mostra solo l'indicatore. Un clic sull'indicatore, o «Mostra / nascondi» nel menu dell'icona di notifica, fa tornare il pannello."),
"Readings": ("Hodnoty", "Lecturas", "Messwerte", "Mesures", "Letture"),
"Check what to show.  ▲ ▼ sets the order: two rows, filled column by column.": (
  "Zaškrtněte, co se má zobrazit.  ▲ ▼ mění pořadí: dva řádky, plněné po sloupcích.",
  "Marca lo que se mostrará.  ▲ ▼ fija el orden: dos filas, rellenadas columna a columna.",
  "Ankreuzen, was angezeigt wird.  ▲ ▼ legt die Reihenfolge fest: zwei Zeilen, Spalte für Spalte gefüllt.",
  "Cochez ce qu'il faut afficher.  ▲ ▼ fixe l'ordre : deux lignes, remplies colonne par colonne.",
  "Spunta cosa mostrare.  ▲ ▼ ne stabilisce l'ordine: due righe, riempite colonna per colonna."),
"Move the selected reading up": ("Posunout vybranou hodnotu nahoru", "Subir la lectura seleccionada", "Ausgewählten Messwert nach oben", "Monter la mesure sélectionnée", "Sposta su la lettura selezionata"),
"Move the selected reading down": ("Posunout vybranou hodnotu dolů", "Bajar la lectura seleccionada", "Ausgewählten Messwert nach unten", "Descendre la mesure sélectionnée", "Sposta giù la lettura selezionata"),
"Now: {0}": ("Teď: {0}", "Ahora: {0}", "Jetzt: {0}", "État : {0}", "Ora: {0}"),
"off": ("vypnuto", "desactivado", "aus", "désactivé", "disattivato"),
"inside the taskbar": ("uvnitř hlavního panelu", "dentro de la barra de tareas", "in der Taskleiste", "dans la barre des tâches", "dentro la barra delle applicazioni"),
"over the taskbar (Windows did not let it inside)": (
  "přes hlavní panel (Windows ho dovnitř nepustil)",
  "encima de la barra de tareas (Windows no lo dejó entrar)",
  "über der Taskleiste (Windows hat sie nicht hineingelassen)",
  "par-dessus la barre des tâches (Windows ne l'a pas laissé entrer)",
  "sopra la barra delle applicazioni (Windows non l'ha fatto entrare)"),
"strip above the taskbar": ("pruh nad hlavním panelem", "franja sobre la barra de tareas", "Streifen über der Taskleiste", "bande au-dessus de la barre des tâches", "striscia sopra la barra delle applicazioni"),
"waiting for the taskbar": ("čeká na hlavní panel", "esperando a la barra de tareas", "wartet auf die Taskleiste", "en attente de la barre des tâches", "in attesa della barra delle applicazioni"),
"nothing selected to show": ("není vybráno nic k zobrazení", "no hay nada seleccionado", "nichts zum Anzeigen ausgewählt", "rien n'est sélectionné", "nessuna lettura selezionata"),
"CPU usage": ("Vytížení CPU", "Uso de CPU", "CPU-Auslastung", "Utilisation CPU", "Utilizzo CPU"),
"Memory usage": ("Využití paměti", "Uso de memoria", "Speicherauslastung", "Utilisation mémoire", "Utilizzo memoria"),
"GPU usage": ("Vytížení GPU", "Uso de GPU", "GPU-Auslastung", "Utilisation GPU", "Utilizzo GPU"),
"Disk activity": ("Aktivita disku", "Actividad de disco", "Datenträgeraktivität", "Activité disque", "Attività disco"),
"CPU temperature": ("Teplota CPU", "Temperatura de CPU", "CPU-Temperatur", "Température CPU", "Temperatura CPU"),
"GPU temperature": ("Teplota GPU", "Temperatura de GPU", "GPU-Temperatur", "Température GPU", "Temperatura GPU"),
"Download speed": ("Rychlost stahování", "Velocidad de descarga", "Download-Geschwindigkeit", "Débit descendant", "Velocità di download"),
"Upload speed": ("Rychlost odesílání", "Velocidad de subida", "Upload-Geschwindigkeit", "Débit montant", "Velocità di upload"),
# ---- tiles and graphs (3.4.0) ----
"Fill the row": ("Přes celou šířku", "Llenar la fila", "Zeile füllen", "Remplir la ligne", "Riempi la riga"),
"Stretch the tiles across the whole row instead of keeping them square. Shared with Fans.": (
  "Roztáhne dlaždice přes celý řádek, místo aby zůstaly čtvercové. Společné se stránkou Ventilátory.",
  "Estira los mosaicos a lo ancho de toda la fila en lugar de mantenerlos cuadrados. Compartido con Ventiladores.",
  "Streckt die Kacheln über die ganze Zeile, statt sie quadratisch zu lassen. Gilt auch für Lüfter.",
  "Étire les tuiles sur toute la ligne au lieu de les garder carrées. Partagé avec Ventilateurs.",
  "Allarga i riquadri su tutta la riga invece di lasciarli quadrati. Condiviso con Ventole."),
# ---- process lists (3.3.0) ----
"TOP DISK": ("TOP DISK", "TOP DISCO", "TOP DISK", "TOP DISQUE", "TOP DISCO"),
"Top disk": ("Top disk", "Top disco", "Top Datenträger", "Top disque", "Top disco"),
"Process lists": ("Seznamy procesů", "Listas de procesos", "Prozesslisten", "Listes de processus", "Elenchi dei processi"),
"Processes shown": ("Počet procesů", "Procesos mostrados", "Angezeigte Prozesse", "Processus affichés", "Processi mostrati"),
"How many processes each list shows: TOP CPU, RAM, GPU and disk.": (
  "Kolik procesů ukáže každý seznam: TOP CPU, RAM, GPU a disk.",
  "Cuántos procesos muestra cada lista: TOP CPU, RAM, GPU y disco.",
  "Wie viele Prozesse jede Liste zeigt: TOP CPU, RAM, GPU und Datenträger.",
  "Nombre de processus affichés par chaque liste : TOP CPU, RAM, GPU et disque.",
  "Quanti processi mostra ogni elenco: TOP CPU, RAM, GPU e disco."),
"Text size of the top-process lists.": ("Velikost textu seznamů procesů.", "Tamaño del texto de las listas de procesos.", "Textgröße der Prozesslisten.", "Taille du texte des listes de processus.", "Dimensione del testo degli elenchi dei processi."),
"TOP DISK counts what each program reads and writes, files served from the cache included, so it can run higher than the DISK graph.": (
  "TOP DISK počítá, co který program čte a zapisuje, včetně souborů z mezipaměti, takže může ukazovat víc než graf DISK.",
  "TOP DISCO cuenta lo que cada programa lee y escribe, incluidos los archivos servidos desde la caché, así que puede superar al gráfico DISCO.",
  "TOP DISK zählt, was jedes Programm liest und schreibt, auch aus dem Cache bediente Dateien; daher kann es über dem DISK-Diagramm liegen.",
  "TOP DISQUE compte ce que chaque programme lit et écrit, fichiers servis depuis le cache compris, et peut donc dépasser le graphique DISQUE.",
  "TOP DISCO conta ciò che ogni programma legge e scrive, compresi i file serviti dalla cache, quindi può superare il grafico DISCO."),
# ---- new-version check (3.2.0) ----
"New version": ("Nová verze", "Nueva versión", "Neue Version", "Nouvelle version", "Nuova versione"),
"New version available": ("K dispozici je nová verze", "Hay una nueva versión", "Neue Version verfügbar", "Nouvelle version disponible", "Nuova versione disponibile"),
"LoadView {0} is out - you have {1}.": ("Vyšel LoadView {0} – vy máte {1}.", "Ya está LoadView {0}; tú tienes la {1}.", "LoadView {0} ist erschienen – Sie haben {1}.", "LoadView {0} est sorti – vous avez la {1}.", "È uscito LoadView {0}: tu hai la {1}."),
"Released {0}.": ("Vydáno {0}.", "Publicada el {0}.", "Veröffentlicht am {0}.", "Publiée le {0}.", "Pubblicata il {0}."),
"Open the download page": ("Otevřít stránku ke stažení", "Abrir la página de descarga", "Downloadseite öffnen", "Ouvrir la page de téléchargement", "Apri la pagina di download"),
"Opens the release on GitHub in your browser.": ("Otevře vydání na GitHubu v prohlížeči.", "Abre la versión en GitHub en tu navegador.", "Öffnet die Version auf GitHub im Browser.", "Ouvre la version sur GitHub dans votre navigateur.", "Apre la versione su GitHub nel browser."),
"Put the new LoadView.exe in place of this one; your settings stay. If you use the accurate CPU temperature, Windows asks for administrator permission once for the new version.": (
  "Nový LoadView.exe dejte na místo tohoto; nastavení zůstane. Pokud používáte přesnou teplotu CPU, Windows se u nové verze jednou zeptá na oprávnění správce.",
  "Pon el nuevo LoadView.exe en lugar de este; tu configuración se conserva. Si usas la temperatura de CPU precisa, Windows pedirá permiso de administrador una vez para la nueva versión.",
  "Ersetzen Sie diese LoadView.exe durch die neue; Ihre Einstellungen bleiben erhalten. Wenn Sie die genaue CPU-Temperatur nutzen, fragt Windows für die neue Version einmal nach Administratorrechten.",
  "Remplacez ce LoadView.exe par le nouveau ; vos réglages sont conservés. Si vous utilisez la température CPU précise, Windows demandera une fois l'autorisation administrateur pour la nouvelle version.",
  "Sostituisci questo LoadView.exe con quello nuovo; le impostazioni restano. Se usi la temperatura CPU precisa, Windows chiederà una volta il permesso di amministratore per la nuova versione."),
"What's new": ("Co je nového", "Novedades", "Neuigkeiten", "Nouveautés", "Novità"),
"The release notes are in English.": ("Poznámky k vydání jsou v angličtině.", "Las notas de la versión están en inglés.", "Die Versionshinweise sind auf Englisch.", "Les notes de version sont en anglais.", "Le note di rilascio sono in inglese."),
"Refresh rate": ("Obnovovací frekvence", "Frecuencia de actualización", "Aktualisierungsrate", "Fréquence d'actualisation", "Frequenza di aggiornamento"),
"New versions": ("Nové verze", "Nuevas versiones", "Neue Versionen", "Nouvelles versions", "Nuove versioni"),
"Check for new versions": ("Hledat aktualizace", "Buscar actualizaciones", "Nach Updates suchen", "Vérifier les mises à jour", "Cerca aggiornamenti"),
"Asks GitHub (api.github.com) for LoadView's latest release a little after start, twice a day and when Settings opens. Nothing else is sent, and nothing is downloaded or installed: a newer version shows up here, on a page of its own.": (
  "Zeptá se GitHubu (api.github.com) na nejnovější vydání LoadView chvíli po startu, dvakrát denně a při otevření Nastavení. Nic dalšího se neposílá a nic se nestahuje ani neinstaluje: novější verze se objeví tady, na vlastní stránce.",
  "Pregunta a GitHub (api.github.com) por la última versión de LoadView poco después de iniciarse, dos veces al día y al abrir la configuración. No se envía nada más ni se descarga o instala nada: una versión nueva aparece aquí, en su propia página.",
  "Fragt GitHub (api.github.com) kurz nach dem Start, zweimal täglich und beim Öffnen der Einstellungen nach der neuesten LoadView-Version. Sonst wird nichts gesendet und nichts heruntergeladen oder installiert: Eine neuere Version erscheint hier auf einer eigenen Seite.",
  "Demande à GitHub (api.github.com) la dernière version de LoadView peu après le démarrage, deux fois par jour et à l'ouverture des réglages. Rien d'autre n'est envoyé, rien n'est téléchargé ni installé : une version plus récente apparaît ici, sur sa propre page.",
  "Chiede a GitHub (api.github.com) l'ultima versione di LoadView poco dopo l'avvio, due volte al giorno e all'apertura delle impostazioni. Non viene inviato altro e non si scarica né installa nulla: una versione più recente compare qui, in una pagina tutta sua."),
# ---- first-start internet question (3.2.0) ----
"LoadView - internet connections": ("LoadView – připojení k internetu", "LoadView: conexiones a internet", "LoadView – Internetverbindungen", "LoadView – connexions à Internet", "LoadView – connessioni a internet"),
"LoadView can use the internet for the things below. Choose what you want; you can change it any time in Settings.": (
  "LoadView může internet použít na věci níže. Vyberte, co chcete; v Nastavení to můžete kdykoli změnit.",
  "LoadView puede usar internet para lo siguiente. Elige lo que quieras; puedes cambiarlo cuando quieras en la configuración.",
  "LoadView kann das Internet für Folgendes nutzen. Wählen Sie, was Sie möchten; in den Einstellungen lässt es sich jederzeit ändern.",
  "LoadView peut utiliser Internet pour ce qui suit. Choisissez ce que vous voulez ; vous pourrez le modifier à tout moment dans les réglages.",
  "LoadView può usare internet per quanto segue. Scegli cosa vuoi; puoi cambiarlo in qualsiasi momento nelle impostazioni."),
"Show my public IP address": ("Zobrazovat mou veřejnou IP adresu", "Mostrar mi dirección IP pública", "Meine öffentliche IP-Adresse anzeigen", "Afficher mon adresse IP publique", "Mostra il mio indirizzo IP pubblico"),
"Asks api.ipify.org every 10 minutes. Off: only your local network address is shown.": (
  "Ptá se api.ipify.org každých 10 minut. Vypnuto: zobrazí se jen adresa v místní síti.",
  "Pregunta a api.ipify.org cada 10 minutos. Desactivado: solo se muestra tu dirección de red local.",
  "Fragt alle 10 Minuten api.ipify.org. Aus: Es wird nur Ihre Adresse im lokalen Netz angezeigt.",
  "Interroge api.ipify.org toutes les 10 minutes. Désactivé : seule votre adresse réseau locale est affichée.",
  "Interroga api.ipify.org ogni 10 minuti. Disattivato: viene mostrato solo l'indirizzo della rete locale."),
"Also show its country and flag": ("Zobrazovat i její zemi a vlajku", "Mostrar también su país y bandera", "Auch Land und Flagge anzeigen", "Afficher aussi son pays et son drapeau", "Mostra anche paese e bandiera"),
"Asks ipwho.is once per address and fetches the flag from flagcdn.com.": (
  "Zeptá se ipwho.is jednou za každou adresu a vlajku stáhne z flagcdn.com.",
  "Pregunta a ipwho.is una vez por dirección y descarga la bandera de flagcdn.com.",
  "Fragt ipwho.is einmal pro Adresse und lädt die Flagge von flagcdn.com.",
  "Interroge ipwho.is une fois par adresse et télécharge le drapeau depuis flagcdn.com.",
  "Interroga ipwho.is una volta per indirizzo e scarica la bandiera da flagcdn.com."),
"Asks GitHub (api.github.com) a little after start and twice a day. Nothing is downloaded or installed by itself.": (
  "Ptá se GitHubu (api.github.com) chvíli po startu a dvakrát denně. Nic se samo nestahuje ani neinstaluje.",
  "Pregunta a GitHub (api.github.com) poco después de iniciarse y dos veces al día. No se descarga ni instala nada por sí solo.",
  "Fragt GitHub (api.github.com) kurz nach dem Start und zweimal täglich. Nichts wird von selbst heruntergeladen oder installiert.",
  "Interroge GitHub (api.github.com) peu après le démarrage et deux fois par jour. Rien n'est téléchargé ni installé tout seul.",
  "Interroga GitHub (api.github.com) poco dopo l'avvio e due volte al giorno. Nulla viene scaricato o installato da solo."),
"Nothing about you or your PC is sent, and there is no telemetry. The optional accurate CPU temperature downloads its driver only when you turn it on, and asks first.": (
  "Nic o vás ani o vašem počítači se neposílá a žádná telemetrie není. Volitelná přesná teplota CPU stahuje svůj ovladač, jen když ji zapnete, a nejdřív se zeptá.",
  "No se envía nada sobre ti ni tu PC, y no hay telemetría. La temperatura de CPU precisa, opcional, descarga su controlador solo cuando la activas, y antes pregunta.",
  "Nichts über Sie oder Ihren PC wird gesendet, und es gibt keine Telemetrie. Die optionale genaue CPU-Temperatur lädt ihren Treiber nur, wenn Sie sie einschalten, und fragt vorher.",
  "Rien sur vous ni sur votre PC n'est envoyé, et il n'y a aucune télémétrie. La température CPU précise, facultative, ne télécharge son pilote que si vous l'activez, et demande d'abord.",
  "Non viene inviato nulla su di te o sul tuo PC e non c'è telemetria. La temperatura CPU precisa, facoltativa, scarica il suo driver solo quando la attivi, e prima chiede."),
"Privacy details": ("Podrobnosti o soukromí", "Detalles de privacidad", "Details zum Datenschutz", "Détails sur la confidentialité", "Dettagli sulla privacy"),
# ---- dock to edge (3.2.0) ----
"Dock to edge": ("Ukotvit k okraji", "Acoplar al borde", "Am Rand andocken", "Ancrer au bord", "Aggancia al bordo"),
"Top": ("Nahoře", "Arriba", "Oben", "En haut", "In alto"),
"Bottom": ("Dole", "Abajo", "Unten", "En bas", "In basso"),
"Reserve the space": ("Rezervovat místo", "Reservar el espacio", "Platz reservieren", "Réserver la place", "Riserva lo spazio"),
"Holds the overlay against an edge of the monitor it is on. Left or right, it becomes a full-height sidebar; top or bottom, its sections line up side by side in a band as tall as a graph - at the bottom, right above the taskbar.": (
  "Přidrží panel u okraje monitoru, na kterém je. Vlevo nebo vpravo z něj bude postranní panel přes celou výšku; nahoře nebo dole se sekce seřadí vedle sebe do pruhu vysokého jako graf – dole přímo nad hlavním panelem.",
  "Mantiene el panel contra un borde del monitor en el que está. A la izquierda o a la derecha se convierte en una barra lateral de altura completa; arriba o abajo, sus secciones se alinean una junto a otra en una franja tan alta como un gráfico; abajo, justo encima de la barra de tareas.",
  "Hält das Overlay an einem Rand des Monitors, auf dem es steht. Links oder rechts wird es zur Seitenleiste über die volle Höhe; oben oder unten stehen seine Abschnitte nebeneinander in einem Band, so hoch wie ein Diagramm – unten direkt über der Taskleiste.",
  "Maintient le panneau contre un bord de l'écran où il se trouve. À gauche ou à droite, il devient une barre latérale pleine hauteur ; en haut ou en bas, ses sections s'alignent côte à côte dans une bande aussi haute qu'un graphique – en bas, juste au-dessus de la barre des tâches.",
  "Tiene il pannello contro un bordo del monitor su cui si trova. A sinistra o a destra diventa una barra laterale a tutta altezza; in alto o in basso le sue sezioni si affiancano in una striscia alta quanto un grafico – in basso, subito sopra la barra delle applicazioni."),
"The right-click menu has the same choice, under Dock to edge.": (
  "Stejnou volbu má menu pravého tlačítka pod „Ukotvit k okraji“.",
  "El menú contextual ofrece la misma opción, en «Acoplar al borde».",
  "Das Rechtsklickmenü bietet dieselbe Wahl unter „Am Rand andocken“.",
  "Le menu contextuel propose le même choix, sous « Ancrer au bord ».",
  "Il menu del clic destro offre la stessa scelta, sotto «Aggancia al bordo»."),
"Keep the strip for the overlay, the way the taskbar keeps its own: maximized windows stop at its edge instead of covering it. Unticked, windows can still go underneath.": (
  "Vyhradí pruh panelu, stejně jako si hlavní panel vyhrazuje ten svůj: maximalizovaná okna se zastaví u jeho okraje, místo aby ho překryla. Nezaškrtnuté: okna můžou zajet pod něj.",
  "Reserva la franja para el panel, como la barra de tareas reserva la suya: las ventanas maximizadas se detienen en su borde en lugar de taparlo. Sin marcar, las ventanas pueden pasar por debajo.",
  "Hält den Streifen für das Overlay frei, wie die Taskleiste ihren: Maximierte Fenster enden an seinem Rand, statt es zu verdecken. Ohne Haken können Fenster darunter liegen.",
  "Réserve la bande au panneau, comme la barre des tâches réserve la sienne : les fenêtres agrandies s'arrêtent à son bord au lieu de le recouvrir. Décoché, les fenêtres peuvent passer dessous.",
  "Riserva la striscia al pannello, come fa la barra delle applicazioni con la sua: le finestre ingrandite si fermano al suo bordo invece di coprirlo. Senza spunta, le finestre possono passarci sotto."),
"Graphs above the taskbar: dock the overlay to the bottom, on the Window page.": (
  "Grafy nad hlavním panelem: ukotvěte panel LoadView dole, na stránce Okno.",
  "Gráficos sobre la barra de tareas: acopla el panel abajo, en la página Ventana.",
  "Diagramme über der Taskleiste: Overlay unten andocken, auf der Seite Fenster.",
  "Des graphiques au-dessus de la barre des tâches : ancrez le panneau en bas, page Fenêtre.",
  "Grafici sopra la barra delle applicazioni: aggancia il pannello in basso, nella pagina Finestra."),
}

# Deliberately the same in every language.
IDENTITY = {"CPU", "GPU", "IP", "OK", "Auto", "TOP CPU", "TOP RAM", "TOP GPU", "Top CPU", "Top RAM", "Top GPU",
            "English", "Čeština", "Español", "Deutsch", "Français", "Italiano",
            "°C  Celsius", "°F  Fahrenheit"}

LANGS = [("Czech", 0), ("Spanish", 1), ("German", 2), ("French", 3), ("Italian", 4)]

def cs_escape(s):
    return s.replace("\\", "\\\\").replace("\"", "\\\"")

if __name__ == "__main__":
    import io, sys
    src = sys.argv[1]
    for name, idx in LANGS:
        lines = []
        lines.append("using System.Collections.Generic;")
        lines.append("")
        lines.append("namespace LoadView")
        lines.append("{")
        lines.append("    // Generated by tools/translations.py - edit that, not this. English is the key;")
        lines.append("    // anything missing here falls back to it.")
        lines.append("    internal static partial class Lang")
        lines.append("    {")
        lines.append("        private static void Load%s(Dictionary<string, string> d)" % name)
        lines.append("        {")
        for k in sorted(T, key=lambda x: x.lower()):
            v = T[k][idx]
            lines.append('            d["%s"] = "%s";' % (cs_escape(k), cs_escape(v)))
        lines.append("        }")
        lines.append("    }")
        lines.append("}")
        io.open("%s/Lang%s.cs" % (src, name), "w", encoding="utf-8", newline="\n").write("\n".join(lines) + "\n")
        print(name, len(T), "entries")
