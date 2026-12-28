# VoltManager — verifica locale del 28 dicembre 2026

Branch Dev, base 8235f0c. Il backend è organizzato per dominio in Host, Shell, WebView, Interop e Features. La dashboard espone sette sezioni HTML e i widget hanno un punto di ingresso dedicato.

I file JavaScript sono passati da 42 a 112. Dei 112 attuali, 34 gestiscono la localizzazione. Il catalogo unico di oltre 4.300 righe ha lasciato posto a file da massimo 490 righe. Gli altri moduli arrivano a 430 righe. Queste misure descrivono la struttura del codice. Il consumo di CPU e memoria prima e dopo resta da misurare.

La revisione finale ha sincronizzato le operazioni sul timer del monitor, liberato il contatore disco se il primo campionamento fallisce e isolato la cache di ciascun loader. Un test copre la registrazione tardiva delle sezioni.

| Controllo | Esito |
|---|---|
| Release | 0 errori e 0 avvisi |
| App e Setup | 1.101 e 292 superati. Una verifica ACL richiede elevazione |
| JavaScript | 410 superati, variante ZIP pwsh saltata per assenza di PowerShell 7. Sintassi valida per 112 file |
| WindowsHarness deterministic | 23 superati |
| WindowsHarness ui-smoke | 12 superati e zero violazioni CSP. WebView2 ha caricato la risorsa aggiornata senza un riscontro dalla cache su disco, quindi la sua rimozione resta indimostrata |
| build.ps1 -SkipInstaller | Tre eseguibili presenti in publish, 132 risorse web identiche ai sorgenti, js/package.json escluso |

I risultati locali sono in TestResults/phase4.tap e nelle cartelle phase4-deterministic e phase4-ui-smoke. Per i cinque scenari tray-lifecycle serve il desktop temporaneo del runner Windows di GitHub Actions previsto da .github/workflows/ci.yml.
