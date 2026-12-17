# Ritiro del controllo remoto LAN in VoltManager V1

L'app non include più il server LAN, il client per telefono, la relativa
configurazione o le chiamate del bridge WebView. Restano i comandi locali,
l'area di notifica, la Jump List, le azioni pianificate, i profili energetici
e i controlli in uscita per gli aggiornamenti GitHub.

La pulizia di una versione precedente si attiva soltanto dopo che
l'installazione o l'aggiornamento è terminato con successo, se l'inventario
autenticato identifica una build con la funzione LAN e il nuovo pacchetto non
la contiene. Non si applica a nuove installazioni, aggiornamenti falliti o
pacchetti Preview che includono ancora il controllo remoto.

- I due file del PIN vengono cercati soltanto nel profilo locale verificato
  dell'utente presente; cartelle collegate, altre utenze e percorsi non
  verificabili vengono lasciati intatti.
- La regola firewall si può rimuovere soltanto se nome, descrizione e percorso
  dell'eseguibile corrispondono senza ambiguità alla versione installata prima
  dell'aggiornamento.
- Gli eventuali certificati non vengono rimossi durante l'upgrade: le build
  precedenti non registravano un'impronta che permettesse di attribuirli con
  certezza. La gestione in disinstallazione non cambia.
- Le impostazioni LAN precedenti sono ignorate e non riappaiono al normale
  salvataggio; non viene riscritto o cancellato alcun backup per bonificarle.
  I pacchetti portatili non eseguono la migrazione dell'installer.

## Checklist di verifica

- [x] Rimossi i servizi LAN, gli handler, la configurazione e la dipendenza web
  dell'app Windows.
- [x] Aggiornati i contratti del bridge e aggiunti test per l'upgrade, la
  configurazione legacy e i comandi locali, senza avviare operazioni di sistema.
- [ ] Eseguire build e suite C# su Windows, quindi verificare con un aggiornamento
  isolato che non compaiano listener o elementi LAN e che tray, Jump List e
  pianificazione restino disponibili.
