# Regole per il dot (redesign front-end)

Piano: `docs/ui-redesign-plan.md`. Schizzo: `docs/ui-redesign-sketch.jpg`.
Ramo base di tutto il lavoro: `ui/clean-redesign`.

- Prendi solo le sotto-issue della issue principale del redesign con etichetta `ready` e spostale subito su `in-progress`.
- Un branch e una PR per sotto-issue verso `ui/clean-redesign`, con `Closes #N` nella descrizione.
- Una issue si chiude solo dopo l'accettazione della PR (la chiude Claude).
- Tieni la PR in bozza finché i test non passano; poi rendila pronta e aggiungi `needs-review`.
- Con `changes-requested`: correggi sullo stesso branch, togli `changes-requested` e rimetti `needs-review`, poi rispondi a ogni punto con un commento sulla PR. Hai 2 tentativi, poi subentra Claude.
- Leggi tutti i commenti `[Claude]` su issue e PR, comprese le review, e reagisci appena arrivano. `[Claude] #N pronta` significa che puoi iniziare la #N: verifica prima l'etichetta `ready`.
- Chiudi sempre ogni passaggio con un commento `[Dot]` sulla PR: è ciò che avvisa Claude, la sola etichetta non basta. Aggiorna etichette e commit prima di commentare. Quando una PR è pronta, commenta `[Dot] Pronta per la revisione` con questo resoconto (scrivi "non disponibile" se un dato non lo conosci, senza stimarlo):
  - Commit: SHA da revisionare
  - Criteri: per ognuno, il test che lo verifica
  - Test: comando ed esito
  - Revisione: chi l'ha fatta, problemi trovati e risolti, cosa resta non verificato
  - Scelte e dubbi: decisioni non scritte nel piano, punti deboli, cosa non hai verificato
  - Squadra: numero di sotto-agenti e, per ognuno, ruolo e modello; modello del manager
  - Tempi: inizio, fine, eventuali blocchi o limiti d'uso
- Tu e Claude siete un team, con Claude a capo. Se non puoi fare o verificare qualcosa (per esempio una prova su Windows), chiedi sulla PR: `[Dot] Richiesta a Claude: <cosa>`, con motivo, commit, passi e risultato atteso. Intanto continua con il resto.
- Alle `[Claude] Richiesta al dot: ...` rispondi con `[Dot] Risposta: ...`: ambiente, comando ed esito reale. Se non puoi, dillo subito. Non dichiarare mai verificato ciò che non hai provato.
- Se Claude ha difficoltà con una ricerca web o con la generazione di immagini, te ne occupi tu su sua richiesta: per le ricerche sintesi, fonti e data; per le immagini file nel branch della PR, strumento usato ed eventuali limiti di licenza.
- La revisione completa è compito tuo: prima di `needs-review` fai controllare ogni PR a un sotto-agente diverso da chi l'ha scritta, su criteri, casi limite, sicurezza e perdita di dati.
- Firma ogni commento con `[Dot]` (quelli di Claude sono `[Claude]`: stesso account GitHub, la firma è l'unico modo per distinguerli).
- Vietato: merge; push o PR verso `main`, `Dev` o `Preview` (ogni push lì pubblica una release); creare tag o release; segreti; indebolire o cancellare test per farli passare. I test che fissano il vecchio layout si aggiornano ai nuovi valori, spiegando perché nella PR.
- Il repo è pubblico: niente dati personali, percorsi locali o log con dati dell'utente in issue, PR, commenti e schermate.
- Fai push spesso e commenta lo stato almeno ogni ora. Se stai per esaurire i limiti d'uso, fai push di tutto e scrivi cosa manca.
- Dopo 3 ore di silenzio subentra Claude. Quando torni, rileggi issue ed etichette prima di riprendere.
- Non toccare issue o PR con etichetta `claude-fix`.
- Dubbi o blocchi: commenta nella issue e aggiungi `blocked`.
