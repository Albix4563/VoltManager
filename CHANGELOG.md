# Changelog

Tutte le modifiche rilevanti a VoltManager sono documentate in questo file.
Il formato segue [Keep a Changelog](https://keepachangelog.com/it/1.1.0/).

## [Non rilasciato]

### Rimosso

- **Temperature.** Rimossi il rilevamento, i widget e la protezione termica di VoltManager. Restano utilizzo di CPU/GPU/RAM, frequenze e dati batteria. Le protezioni di Windows e del firmware non vengono modificate.

- **Pulizia disco e ottimizzazione RAM.** Rimossi la cancellazione dei file temporanei, il collegamento a Pulizia disco di Windows e i comandi manuali e automatici per svuotare la RAM standby. Restano il monitoraggio di RAM e dischi e l’analisi dello spazio occupato.

- **Archiviazione di sola lettura.** Rimosso anche il collegamento a Ottimizza unità di Windows. Rimangono spazio totale, occupato e libero, percentuale di utilizzo e analisi su richiesta.

- **Controllo remoto LAN.** VoltManager non apre più il server di comando sulla rete locale e non espone le relative preferenze. I comandi sul PC, dalla Jump List e dall'area di notifica, le azioni pianificate e i profili energetici restano disponibili.

### Ottimizzato

- **Interfaccia più reattiva: animazioni accorciate.** Il budget di movimento era tarato su tempi molto lunghi (feedback al passaggio del mouse 320 ms, cambio vista 440 ms di uscita + 680 ms di entrata con ritardo a cascata di 95/190/285 ms), così un clic sembrava fermo per oltre un secondo anche su PC veloci. Ora il feedback è immediato (120 ms), il cambio vista si assesta in circa 350 ms e la cascata usa 30 ms per elemento; restano invariati easing, trasformazioni e rispetto di `prefers-reduced-motion`.
- **Host più efficiente in idle e nell'area di notifica.** Le notifiche di automazione CPU vengono emesse solo quando cambia lo stato operativo, la lettura dei nomi dei piani custom evita chiamate ripetute a `powercfg`. Ridotti anche i polling, le enumerazioni GPU e le allocazioni superflue; rimossi due parametri WebView non utilizzati.
- **Frontend più leggero durante il monitoraggio.** Le metriche aggiornano lo stato dell'interfaccia tramite gli eventi host, senza osservare ad ogni frame i contatori DOM; l'osservazione del tour si limita al relativo contenitore. Widget e cronologia batteria evitano riscritture identiche, i timer ignorano la pagina nascosta e le animazioni decorative rispettano i livelli prestazionali e le preferenze di movimento ridotto.

### Aggiunto

- **Widget launcher più personalizzabili e leggibili.** I launcher di gioco e le applicazioni hanno ora due widget separati. Basta trascinare un collegamento di Windows (.lnk), un .url o un .exe sul widget per aggiungerlo, fino a 10 elementi per widget; clic destro su un elemento per rimuoverlo o nasconderlo. Orientamento orizzontale/verticale e taglia mini/media/grande sono controlli separati; le icone mantengono una dimensione fissa e il ridimensionamento modifica solo la lunghezza della barra entro limiti leggibili.
- **Cronologia dei cambi piano energetico.** La sezione Piani energetici mostra fino agli ultimi 500 eventi della sessione con data e ora, piano precedente/richiesto/rilevato, origine, motivo ed esito. Include automazioni, selezioni manuali, cambi esterni e problemi; supporta filtri e caricamento progressivo. I dati restano solo in memoria, sopravvivono alla riduzione nell’area di notifica e vengono azzerati alla chiusura o al riavvio di VoltManager.
- **Controllo batteria e automazioni più trasparenti.** La soglia di batteria scarica è ora configurabile; la cronologia batteria offre intervalli 6/24/48 ore, potenza, stato AC/DC ed export CSV. La UI mostra inoltre quale automazione sta controllando il piano energetico attivo.
- **Scorciatoie globali configurabili.** È possibile associare combinazioni globali ai piani energetici, alla modalità automatica e al toggle Mantieni PC attivo.
- **Profili app estesi.** Ogni profilo per applicazione può richiedere Mantieni PC attivo insieme al piano energetico, senza sovrascrivere la preferenza manuale permanente.

### Corretto

- **Aggiornamento non più segnalato come fallito a installazione riuscita.** L'app aggiornata conferma ora davvero la riapertura al programma di installazione, che prima attendeva invano 90 secondi e mostrava "Aggiornamento non completato" pur con VoltManager già aperto.
- **Cronologia piani — aggiornamenti e cause affidabili.** Gli eventi arrivati durante caricamento o cancellazione non vengono più persi; la cronologia si riallinea al ritorno in primo piano. I tentativi ripetuti della stessa automazione vengono raggruppati anche quando cambiano i valori di utilizzo; i motivi distinguono disattivazione e ripristino senza dichiarare riusciti i comandi falliti. La modifica dei parametri avanzati non riattiva più un piano cambiato nel frattempo e segnala una riapplicazione non verificabile.

- **Sidebar — indicatore della voce attiva disallineato durante compress/expand.**
  Quando si passava dalla barra laterale estesa a quella compatta (o viceversa), il
  selettore luminoso poteva posizionarsi più in basso rispetto alla voce selezionata
  e apparire eccessivamente allungato. Causa: la posizione veniva misurata dentro un
  `requestAnimationFrame` mentre la transizione di larghezza della sidebar (280ms) era
  ancora in corso; con la larghezza ridotta le etichette andavano a capo, producendo
  un'altezza/posizione temporanea che veniva fissata nell'indicatore. Ora le etichette
  di navigazione restano su una sola riga (`white-space: nowrap`) e l'indicatore viene
  rimisurato al termine della transizione di larghezza.
