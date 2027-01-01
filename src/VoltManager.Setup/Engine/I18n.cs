using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace VoltManager.Setup.Engine
{
    public static class I18n
    {
        private static readonly Dictionary<string, string> It = new()
        {
            ["welcome_title"]       = "Benvenuto",
            ["welcome_subtitle"]    = "VoltManager ottimizza automaticamente il piano energetico del tuo PC in base all'utilizzo CPU, riducendo i consumi senza compromettere le prestazioni.",
            ["welcome_info"]        = "Clicca Avanti per configurare l'installazione.",
            ["feat1_t"]             = "Ottimizzazione automatica",
            ["feat1_d"]            = "Cambia il piano energetico in tempo reale in base al carico CPU.",
            ["feat2_t"]             = "Consumi ridotti",
            ["feat2_d"]            = "Meno consumi quando il PC è inattivo.",
            ["feat3_t"]             = "Prestazioni intatte",
            ["feat3_d"]            = "Piena potenza quando serve, senza compromessi.",
            ["options_title"]       = "Opzioni di installazione",
            ["options_folder"]      = "Cartella di installazione",
            ["options_browse"]      = "Sfoglia…",
            ["options_desktop"]     = "Crea collegamento sul desktop",
            ["options_desktop_d"]  = "Aggiunge un'icona di avvio sul desktop.",
            ["options_startup"]     = "Avvia con Windows",
            ["options_startup_d"]  = "VoltManager parte automaticamente all'accesso.",
            ["options_launch"]      = "Avvia VoltManager al termine dell'installazione",
            ["options_launch_d"]   = "Apre l'app non appena l'installazione è completata.",
            ["options_channel"]       = "Versione",
            ["options_channel_stable"] = "Stabile",
            ["options_channel_dev"] = "Dev (Alpha)",
            ["options_channel_unknown"] = "canale non verificato",
            ["options_channel_bundled"] = "Usa il pacchetto incluso ({0})",
            ["options_channel_download_preview"] = "Scarica Preview (Beta)",
            ["options_channel_stable_d"] = "Installa i file inclusi in questo Setup. Il canale di aggiornamento già salvato non cambia.",
            ["options_channel_preview"] = "Preview (Beta)",
            ["options_channel_preview_d"] = "Scarica e installa subito l'ultima build Preview da GitHub. Può contenere funzioni sperimentali.",
            ["status_download_preview"] = "Download versione Preview (Beta) da GitHub…",
            ["err_preview_norelease"]  = "Nessuna versione Preview disponibile su GitHub.",
            ["err_preview_noasset"]    = "La release Preview non contiene il file di installazione.",
            ["err_preview_download"]   = "Download della versione Preview non riuscito:",
            ["err_preview_payload"]    = "Impossibile leggere i file della versione Preview scaricata.",
            ["install_target_title"]   = "Cartella di installazione non valida",
            ["install_target_invalid"] = "La cartella selezionata non \u00E8 sicura per l'installazione.\n\n{0}",
            ["install_target_suggest"] = "La cartella selezionata non \u00E8 sicura per l'installazione.\n\n{0}\n\nVuoi usare invece:\n{1}",
            ["uninstall_target_invalid"] = "Destinazione di disinstallazione non valida.\n\n{0}",
            ["progress_title"]      = "Installazione in corso…",
            ["progress_wait"]       = "Attendere, non chiudere questa finestra.",
            ["done_title"]          = "Installazione completata",
            ["done_title_err"]      = "Installazione non riuscita",
            ["update_title"] = "Aggiornamento VoltManager",
            ["update_description"] = "Stiamo installando la nuova versione. Segui l'avanzamento qui sotto.",
            ["update_mode"] = "Installazione e aggiornamento",
            ["update_minimize_hint"] = "La finestra può essere ridotta a icona: l'aggiornamento continua in background.",
            ["update_progress"] = "Avanzamento dell'aggiornamento",
            ["update_stage_prepare"] = "Preparazione",
            ["update_stage_install"] = "Installazione file",
            ["update_stage_finalize"] = "Finalizzazione",
            ["update_stage_reopen"] = "Riapertura",
            ["update_version"] = "Versione {0}",
            ["update_ready_timeout"] = "Aggiornamento installato. VoltManager non ha confermato la riapertura.",
            ["update_failure_title"] = "Aggiornamento non completato",
            ["update_failed_status"] = "Consulta il log per informazioni sull'errore.",
            ["update_log"] = "Mostra log",
            ["update_log_hide"] = "Nascondi log",
            ["update_log_source_update"] = "Log aggiornamento",
            ["update_log_source_app"] = "Log applicazione",
            ["update_log_refresh"] = "Aggiorna",
            ["update_log_viewer"] = "Contenuto del log",
            ["update_log_missing"] = "Il file di log non è ancora disponibile.",
            ["update_log_empty"] = "Il file di log è vuoto.",
            ["update_log_unreadable"] = "Impossibile leggere il file di log.",
            ["update_retry_launch"] = "Riprova avvio",
            ["done_sub"]            = "VoltManager è stato installato correttamente.",
            ["done_warning"]        = "Installazione completata con avvisi:",
            ["done_launch"]         = "Avvia VoltManager",
            ["uninst_title"]        = "Disinstallazione",
            ["uninst_confirm"]      = "Rimuovere VoltManager dal computer?",
            ["uninst_sub"]          = "Verranno rimossi programma, cache, log e credenziali LAN.",
            ["uninst_item1"]        = "File del programma e collegamenti",
            ["uninst_item2"]        = "Voce in App e funzionalità",
            ["uninst_item3"]        = "Bilanciato se è attivo un piano gestito da VoltManager",
            ["uninst_warn"]         = "Operazione non reversibile. Puoi rimuovere eventuali piani energetici aggiuntivi rimasti dal Pannello di controllo. Alcuni file potrebbero richiedere un riavvio.",
            ["uninst_done"]         = "VoltManager è stato disinstallato.",
            ["uninst_title_err"]    = "Disinstallazione non riuscita",
            ["uninst_purge"]        = "Elimina anche impostazioni, cronologia e piani energetici creati da VoltManager",
            ["uninst_notes"]        = "Note sulla disinstallazione:",
            ["uninst_kept"]         = "Impostazioni conservate in {0}",
            ["uninst_reboot"]       = "Rimozione al prossimo riavvio: {0}",
            ["uninst_progress"]     = "Disinstallazione in corso…",
            ["uninst_result"]       = "Risultato",
            ["uninst_leftover"]     = "Rimasto sul disco, eliminabile a mano: {0}",
            ["uninst_foreign"]      = "Conservati in {0} perché estranei a VoltManager o modificati: {1}",
            ["btn_back"]            = "← Indietro",
            ["btn_next"]            = "Avanti →",
            ["btn_install"]         = "Installa",
            ["btn_cancel"]          = "Annulla",
            ["btn_close"]           = "Chiudi",
            ["btn_minimize"]        = "Riduci a icona",
            ["btn_finish"]          = "Fine",
            ["btn_uninstall"]       = "Disinstalla",
            ["status_kill"]         = "Chiusura VoltManager in esecuzione…",
            ["status_migrate"]      = "Rimozione installazione precedente…",
            ["status_extract"]      = "Estrazione file…",
            ["status_webview"]      = "Installazione WebView2 Runtime…",
            ["status_shortcuts"]    = "Creazione collegamenti…",
            ["status_startup"]      = "Configurazione avvio con Windows…",
            ["status_registry"]     = "Registrazione nel sistema…",
            ["status_uninst_kill"]  = "Chiusura VoltManager…",
            ["status_uninst_files"] = "Eliminazione file…",
            ["status_uninst_reg"]   = "Rimozione voce da Programmi…",
        };

        private static readonly Dictionary<string, string> En = new Dictionary<string, string>
        {
            ["welcome_title"]       = "Welcome",
            ["welcome_subtitle"]    = "VoltManager automatically optimizes your PC's power plan based on CPU usage, reducing energy consumption without sacrificing performance.",
            ["welcome_info"]        = "Click Next to configure installation.",
            ["feat1_t"]             = "Automatic optimization",
            ["feat1_d"]            = "Switches the power plan in real time based on CPU load.",
            ["feat2_t"]             = "Lower consumption",
            ["feat2_d"]            = "Use less power while your PC is idle.",
            ["feat3_t"]             = "Performance intact",
            ["feat3_d"]            = "Full power when you need it, no compromise.",
            ["options_title"]       = "Installation options",
            ["options_folder"]      = "Installation folder",
            ["options_browse"]      = "Browse…",
            ["options_desktop"]     = "Create desktop shortcut",
            ["options_desktop_d"]  = "Adds a launch icon on your desktop.",
            ["options_startup"]     = "Start with Windows",
            ["options_startup_d"]  = "VoltManager starts automatically at sign-in.",
            ["options_launch"]      = "Launch VoltManager after installation",
            ["options_launch_d"]   = "Opens the app as soon as setup completes.",
            ["options_channel"]       = "Version",
            ["options_channel_stable"] = "Stable",
            ["options_channel_dev"] = "Dev (Alpha)",
            ["options_channel_unknown"] = "unverified channel",
            ["options_channel_bundled"] = "Use bundled package ({0})",
            ["options_channel_download_preview"] = "Download Preview (Beta)",
            ["options_channel_stable_d"] = "Installs the files bundled with this Setup. Your saved update channel does not change.",
            ["options_channel_preview"] = "Preview (Beta)",
            ["options_channel_preview_d"] = "Downloads and installs the latest Preview build from GitHub immediately. It may include experimental features.",
            ["status_download_preview"] = "Downloading Preview (Beta) build from GitHub…",
            ["err_preview_norelease"]  = "No Preview release available on GitHub.",
            ["err_preview_noasset"]    = "The Preview release does not contain an installer file.",
            ["err_preview_download"]   = "Preview download failed:",
            ["err_preview_payload"]    = "Unable to read the downloaded Preview build files.",
            ["install_target_title"]   = "Invalid installation folder",
            ["install_target_invalid"] = "The selected folder is not safe for installation.\n\n{0}",
            ["install_target_suggest"] = "The selected folder is not safe for installation.\n\n{0}\n\nUse this folder instead?\n{1}",
            ["uninstall_target_invalid"] = "Invalid uninstall target.\n\n{0}",
            ["progress_title"]      = "Installing…",
            ["progress_wait"]       = "Please wait, do not close this window.",
            ["done_title"]          = "Installation complete",
            ["done_title_err"]      = "Installation failed",
            ["update_title"] = "Updating VoltManager",
            ["update_description"] = "Installing the new version. Follow the progress below.",
            ["update_mode"] = "Install and update",
            ["update_minimize_hint"] = "You can minimize this window; the update keeps running in the background.",
            ["update_progress"] = "Update progress",
            ["update_stage_prepare"] = "Preparation",
            ["update_stage_install"] = "File installation",
            ["update_stage_finalize"] = "Finalization",
            ["update_stage_reopen"] = "Reopening",
            ["update_version"] = "Version {0}",
            ["update_ready_timeout"] = "Update installed. VoltManager did not confirm its restart.",
            ["update_failure_title"] = "Update incomplete",
            ["update_failed_status"] = "Open the log for error details.",
            ["update_log"] = "Show logs",
            ["update_log_hide"] = "Hide logs",
            ["update_log_source_update"] = "Update log",
            ["update_log_source_app"] = "App log",
            ["update_log_refresh"] = "Refresh",
            ["update_log_viewer"] = "Log output",
            ["update_log_missing"] = "The log file is not available yet.",
            ["update_log_empty"] = "The log file is empty.",
            ["update_log_unreadable"] = "Unable to read the log file.",
            ["update_retry_launch"] = "Retry launch",
            ["done_sub"]            = "VoltManager has been installed successfully.",
            ["done_warning"]        = "Installation completed with warnings:",
            ["done_launch"]         = "Launch VoltManager",
            ["uninst_title"]        = "Uninstall",
            ["uninst_confirm"]      = "Remove VoltManager from your computer?",
            ["uninst_sub"]          = "Program files, caches, logs and LAN credentials will be removed.",
            ["uninst_item1"]        = "Program files and shortcuts",
            ["uninst_item2"]        = "Entry in Apps & features",
            ["uninst_item3"]        = "Balanced if a VoltManager-managed power plan is active",
            ["uninst_warn"]         = "This action cannot be undone. You can remove any remaining extra power plans from Control Panel. Some files may require a restart.",
            ["uninst_done"]         = "VoltManager has been uninstalled.",
            ["uninst_title_err"]    = "Uninstallation failed",
            ["uninst_purge"]        = "Also delete settings, history and power plans created by VoltManager",
            ["uninst_notes"]        = "Uninstall notes:",
            ["uninst_kept"]         = "Settings kept in {0}",
            ["uninst_reboot"]       = "Removed at next restart: {0}",
            ["uninst_progress"]     = "Uninstalling…",
            ["uninst_result"]       = "Result",
            ["uninst_leftover"]     = "Left on disk, can be deleted manually: {0}",
            ["uninst_foreign"]      = "Kept in {0} because not installed by VoltManager or modified: {1}",
            ["btn_back"]            = "← Back",
            ["btn_next"]            = "Next →",
            ["btn_install"]         = "Install",
            ["btn_cancel"]          = "Cancel",
            ["btn_close"]           = "Close",
            ["btn_minimize"]        = "Minimize",
            ["btn_finish"]          = "Finish",
            ["btn_uninstall"]       = "Uninstall",
            ["status_kill"]         = "Closing running VoltManager…",
            ["status_migrate"]      = "Removing previous installation…",
            ["status_extract"]      = "Extracting files…",
            ["status_webview"]      = "Installing WebView2 Runtime…",
            ["status_shortcuts"]    = "Creating shortcuts…",
            ["status_startup"]      = "Configuring Windows startup…",
            ["status_registry"]     = "Registering in system…",
            ["status_uninst_kill"]  = "Closing VoltManager…",
            ["status_uninst_files"] = "Deleting files…",
            ["status_uninst_reg"]   = "Removing from Programs…",
        };

        private static readonly Dictionary<string, string> Zh = new Dictionary<string, string>
        {
            ["welcome_title"]       = "欢迎",
            ["welcome_subtitle"]    = "VoltManager 会根据 CPU 使用率自动优化电脑的电源计划，在不牺牲性能的情况下降低能耗。",
            ["welcome_info"]        = "点击下一步以配置安装。",
            ["feat1_t"]             = "自动优化",
            ["feat1_d"]            = "根据 CPU 负载实时切换电源计划。",
            ["feat2_t"]             = "更低能耗",
            ["feat2_d"]            = "电脑空闲时更省电。",
            ["feat3_t"]             = "性能不减",
            ["feat3_d"]            = "需要时火力全开，毫不妥协。",
            ["options_title"]       = "安装选项",
            ["options_folder"]      = "安装文件夹",
            ["options_browse"]      = "浏览…",
            ["options_desktop"]     = "创建桌面快捷方式",
            ["options_desktop_d"]  = "在桌面添加启动图标。",
            ["options_startup"]     = "随 Windows 启动",
            ["options_startup_d"]  = "登录时自动启动 VoltManager。",
            ["options_launch"]      = "安装完成后启动 VoltManager",
            ["options_launch_d"]   = "安装完成后立即打开应用。",
            ["options_channel"]       = "版本",
            ["options_channel_stable"] = "稳定版",
            ["options_channel_dev"] = "开发版（Alpha）",
            ["options_channel_unknown"] = "渠道未验证",
            ["options_channel_bundled"] = "使用内置安装包（{0}）",
            ["options_channel_download_preview"] = "下载预览版（Beta）",
            ["options_channel_stable_d"] = "安装此安装程序内置的文件。已保存的更新渠道不会更改。",
            ["options_channel_preview"] = "预览版（Beta）",
            ["options_channel_preview_d"] = "立即从 GitHub 下载并安装最新的预览版本，可能包含实验性功能。",
            ["status_download_preview"] = "正在从 GitHub 下载预览版（Beta）…",
            ["err_preview_norelease"]  = "GitHub 上没有可用的预览版本。",
            ["err_preview_noasset"]    = "预览版本不包含安装文件。",
            ["err_preview_download"]   = "预览版本下载失败：",
            ["err_preview_payload"]    = "无法读取已下载的预览版本文件。",
            ["install_target_title"]   = "Invalid installation folder",
            ["install_target_invalid"] = "The selected folder is not safe for installation.\n\n{0}",
            ["install_target_suggest"] = "The selected folder is not safe for installation.\n\n{0}\n\nUse this folder instead?\n{1}",
            ["uninstall_target_invalid"] = "Invalid uninstall target.\n\n{0}",
            ["progress_title"]      = "正在安装…",
            ["progress_wait"]       = "请稍候，不要关闭此窗口。",
            ["done_title"]          = "安装完成",
            ["done_title_err"]      = "安装失败",
            ["update_title"] = "正在更新 VoltManager",
            ["update_description"] = "正在安装新版本，请查看以下进度。",
            ["update_mode"] = "安装与更新",
            ["update_minimize_hint"] = "你可以将此窗口最小化，更新会在后台继续进行。",
            ["update_progress"] = "更新进度",
            ["update_stage_prepare"] = "准备",
            ["update_stage_install"] = "安装文件",
            ["update_stage_finalize"] = "完成安装",
            ["update_stage_reopen"] = "重新打开",
            ["update_version"] = "版本 {0}",
            ["update_ready_timeout"] = "更新已安装，但 VoltManager 未确认重新启动。",
            ["update_failure_title"] = "更新未完成",
            ["update_failed_status"] = "请查看日志了解错误详情。",
            ["update_log"] = "显示日志",
            ["update_log_hide"] = "隐藏日志",
            ["update_log_source_update"] = "更新日志",
            ["update_log_source_app"] = "应用日志",
            ["update_log_refresh"] = "刷新",
            ["update_log_viewer"] = "日志内容",
            ["update_log_missing"] = "日志文件尚不可用。",
            ["update_log_empty"] = "日志文件为空。",
            ["update_log_unreadable"] = "无法读取日志文件。",
            ["update_retry_launch"] = "重试启动",
            ["done_sub"]            = "VoltManager 已成功安装。",
            ["done_warning"]        = "Installation completed with warnings:",
            ["done_launch"]         = "启动 VoltManager",
            ["uninst_title"]        = "卸载",
            ["uninst_confirm"]      = "要从电脑中移除 VoltManager 吗？",
            ["uninst_sub"]          = "将删除程序文件、缓存、日志和局域网凭据。",
            ["uninst_item1"]        = "程序文件和快捷方式",
            ["uninst_item2"]        = "“应用和功能”中的条目",
            ["uninst_item3"]        = "VoltManager 管理的电源计划处于活动状态时切换为平衡",
            ["uninst_warn"]         = "此操作无法撤销。如有剩余的额外电源计划，可从控制面板删除。部分文件可能需要重启后才能删除。",
            ["uninst_done"]         = "VoltManager 已卸载。",
            ["uninst_title_err"]    = "卸载失败",
            ["uninst_purge"]        = "同时删除设置、历史记录和 VoltManager 创建的电源计划",
            ["uninst_notes"]        = "卸载说明：",
            ["uninst_kept"]         = "设置保留在 {0}",
            ["uninst_reboot"]       = "将在下次重启时删除：{0}",
            ["uninst_progress"]     = "正在卸载…",
            ["uninst_result"]       = "结果",
            ["uninst_leftover"]     = "仍保留在磁盘上，可手动删除：{0}",
            ["uninst_foreign"]      = "保留在 {0} 中（非 VoltManager 安装或已被修改）：{1}",
            ["btn_back"]            = "← 返回",
            ["btn_next"]            = "下一步 →",
            ["btn_install"]         = "安装",
            ["btn_cancel"]          = "取消",
            ["btn_close"]           = "关闭",
            ["btn_minimize"]        = "最小化",
            ["btn_finish"]          = "完成",
            ["btn_uninstall"]       = "卸载",
            ["status_kill"]         = "正在关闭运行中的 VoltManager…",
            ["status_migrate"]      = "正在移除之前的安装…",
            ["status_extract"]      = "正在解压文件…",
            ["status_webview"]      = "正在安装 WebView2 Runtime…",
            ["status_shortcuts"]    = "正在创建快捷方式…",
            ["status_startup"]      = "正在配置 Windows 启动项…",
            ["status_registry"]     = "正在注册到系统…",
            ["status_uninst_kill"]  = "正在关闭 VoltManager…",
            ["status_uninst_files"] = "正在删除文件…",
            ["status_uninst_reg"]   = "正在从程序列表中移除…",
        };

        private static readonly Dictionary<string, string> Es = new()
        {
            ["welcome_title"]       = "Bienvenido",
            ["welcome_subtitle"]    = "VoltManager optimiza automáticamente el plan de energía de tu PC según el uso de CPU, reduciendo el consumo sin sacrificar el rendimiento.",
            ["welcome_info"]        = "Haz clic en Siguiente para configurar la instalación.",
            ["feat1_t"]             = "Optimización automática",
            ["feat1_d"]            = "Cambia el plan de energía en tiempo real según la carga de la CPU.",
            ["feat2_t"]             = "Consumo reducido",
            ["feat2_d"]            = "Menor consumo cuando el PC está inactivo.",
            ["feat3_t"]             = "Rendimiento intacto",
            ["feat3_d"]            = "Máxima potencia cuando la necesitas, sin compromisos.",
            ["options_title"]       = "Opciones de instalación",
            ["options_folder"]      = "Carpeta de instalación",
            ["options_browse"]      = "Examinar…",
            ["options_desktop"]     = "Crear acceso directo en el escritorio",
            ["options_desktop_d"]  = "Añade un icono de inicio en el escritorio.",
            ["options_startup"]     = "Iniciar con Windows",
            ["options_startup_d"]  = "VoltManager se inicia automáticamente al iniciar sesión.",
            ["options_launch"]      = "Iniciar VoltManager al terminar la instalación",
            ["options_launch_d"]   = "Abre la aplicación en cuanto se complete la instalación.",
            ["options_channel"]       = "Versión",
            ["options_channel_stable"] = "Estable",
            ["options_channel_dev"] = "Desarrollo (Alpha)",
            ["options_channel_unknown"] = "canal sin verificar",
            ["options_channel_bundled"] = "Usar el paquete incluido ({0})",
            ["options_channel_download_preview"] = "Descargar la versión Preview (Beta)",
            ["options_channel_stable_d"] = "Instala los archivos incluidos en este instalador. No cambia el canal de actualización guardado.",
            ["options_channel_preview"] = "Vista previa (Beta)",
            ["options_channel_preview_d"] = "Descarga e instala al instante la última versión Preview desde GitHub. Puede incluir funciones experimentales.",
            ["status_download_preview"] = "Descargando la versión Preview (Beta) desde GitHub…",
            ["err_preview_norelease"]  = "No hay ninguna versión Preview disponible en GitHub.",
            ["err_preview_noasset"]    = "La versión Preview no contiene el archivo de instalación.",
            ["err_preview_download"]   = "Error al descargar la versión Preview:",
            ["err_preview_payload"]    = "No se pudieron leer los archivos de la versión Preview descargada.",
            ["install_target_title"]   = "Carpeta de instalaci?n no v?lida",
            ["install_target_invalid"] = "La carpeta seleccionada no es segura para la instalaci?n.\n\n{0}",
            ["install_target_suggest"] = "La carpeta seleccionada no es segura para la instalaci?n.\n\n{0}\n\n?Usar esta carpeta en su lugar?\n{1}",
            ["uninstall_target_invalid"] = "Destino de desinstalaci?n no v?lido.\n\n{0}",
            ["progress_title"]      = "Instalando…",
            ["progress_wait"]       = "Espera, no cierres esta ventana.",
            ["done_title"]          = "Instalación completada",
            ["done_title_err"]      = "Instalación fallida",
            ["update_title"] = "Actualizando VoltManager",
            ["update_description"] = "Instalando la nueva versión. Sigue el progreso a continuación.",
            ["update_mode"] = "Instalación y actualización",
            ["update_minimize_hint"] = "Puedes minimizar esta ventana: la actualización continúa en segundo plano.",
            ["update_progress"] = "Progreso de la actualización",
            ["update_stage_prepare"] = "Preparación",
            ["update_stage_install"] = "Instalación de archivos",
            ["update_stage_finalize"] = "Finalización",
            ["update_stage_reopen"] = "Reapertura",
            ["update_version"] = "Versión {0}",
            ["update_ready_timeout"] = "Actualización instalada. VoltManager no confirmó su reinicio.",
            ["update_failure_title"] = "Actualización incompleta",
            ["update_failed_status"] = "Abre el registro para más detalles.",
            ["update_log"] = "Mostrar registros",
            ["update_log_hide"] = "Ocultar registros",
            ["update_log_source_update"] = "Registro de actualización",
            ["update_log_source_app"] = "Registro de la aplicación",
            ["update_log_refresh"] = "Actualizar",
            ["update_log_viewer"] = "Contenido del registro",
            ["update_log_missing"] = "El archivo de registro aún no está disponible.",
            ["update_log_empty"] = "El archivo de registro está vacío.",
            ["update_log_unreadable"] = "No se pudo leer el archivo de registro.",
            ["update_retry_launch"] = "Reintentar inicio",
            ["done_sub"]            = "VoltManager se ha instalado correctamente.",
            ["done_warning"]        = "Instalaci?n completada con advertencias:",
            ["done_launch"]         = "Iniciar VoltManager",
            ["uninst_title"]        = "Desinstalación",
            ["uninst_confirm"]      = "¿Eliminar VoltManager del equipo?",
            ["uninst_sub"]          = "Se eliminarán el programa, las cachés, los registros y las credenciales LAN.",
            ["uninst_item1"]        = "Archivos del programa y accesos directos",
            ["uninst_item2"]        = "Entrada en Aplicaciones y características",
            ["uninst_item3"]        = "Equilibrado si está activo un plan de energía gestionado por VoltManager",
            ["uninst_warn"]         = "Esta acción no se puede deshacer. Puedes eliminar los planes de energía adicionales que queden desde el Panel de control. Algunos archivos pueden requerir un reinicio.",
            ["uninst_done"]         = "VoltManager se ha desinstalado.",
            ["uninst_title_err"]    = "Desinstalación fallida",
            ["uninst_purge"]        = "Eliminar también los ajustes, el historial y los planes de energía creados por VoltManager",
            ["uninst_notes"]        = "Notas de desinstalación:",
            ["uninst_kept"]         = "Ajustes conservados en {0}",
            ["uninst_reboot"]       = "Se eliminará al reiniciar: {0}",
            ["uninst_progress"]     = "Desinstalando…",
            ["uninst_result"]       = "Resultado",
            ["uninst_leftover"]     = "Sigue en el disco, se puede eliminar manualmente: {0}",
            ["uninst_foreign"]      = "Conservados en {0} por ser ajenos a VoltManager o estar modificados: {1}",
            ["btn_back"]            = "← Atrás",
            ["btn_next"]            = "Siguiente →",
            ["btn_install"]         = "Instalar",
            ["btn_cancel"]          = "Cancelar",
            ["btn_close"]           = "Cerrar",
            ["btn_minimize"]        = "Minimizar",
            ["btn_finish"]          = "Finalizar",
            ["btn_uninstall"]       = "Desinstalar",
            ["status_kill"]         = "Cerrando VoltManager en ejecución…",
            ["status_migrate"]      = "Eliminando instalación anterior…",
            ["status_extract"]      = "Extrayendo archivos…",
            ["status_webview"]      = "Instalando WebView2 Runtime…",
            ["status_shortcuts"]    = "Creando accesos directos…",
            ["status_startup"]      = "Configurando inicio con Windows…",
            ["status_registry"]     = "Registrando en el sistema…",
            ["status_uninst_kill"]  = "Cerrando VoltManager…",
            ["status_uninst_files"] = "Eliminando archivos…",
            ["status_uninst_reg"]   = "Eliminando de Programas…",
        };

        private static string _language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;

        public static string T(string key)
        {
            var dict = ResolveDictionary(_language);
            return dict.TryGetValue(key, out var v) ? v : key;
        }

        private static Dictionary<string, string> ResolveDictionary(string lang)
        {
            if (lang.StartsWith("it", StringComparison.OrdinalIgnoreCase)) return It;
            if (lang.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return Zh;
            if (lang.StartsWith("es", StringComparison.OrdinalIgnoreCase)) return Es;
            return En;
        }

        /// <summary>
        /// Resolves the language with precedence: explicit --lang arg > saved settings > OS culture > English.
        /// Sets the internal _language field so T() works correctly.
        /// </summary>
        public static string Initialize(string? explicitLang = null, string? settingsLang = null)
        {
            string resolved;
            // 1. Explicit --lang argument
            if (!string.IsNullOrEmpty(explicitLang) && IsSupported(explicitLang))
            {
                resolved = Normalize(explicitLang);
            }
            // 2. Saved settings language
            else if (!string.IsNullOrEmpty(settingsLang) && IsSupported(settingsLang))
            {
                resolved = Normalize(settingsLang);
            }
            // 3. OS culture
            else
            {
                var osName = CultureInfo.CurrentUICulture.Name;
                if (osName.StartsWith("es", StringComparison.OrdinalIgnoreCase)) resolved = "es";
                else if (osName.StartsWith("it", StringComparison.OrdinalIgnoreCase)) resolved = "it";
                else if (osName.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) resolved = "zh";
                else resolved = "en";
            }

            // Update the readonly field via reflection (pragmatic for setup tool).
            typeof(I18n).GetField("_language",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                .SetValue(null, resolved);
            return resolved;
        }

        /// <summary>
        /// Reads the language from %APPDATA%\VoltManager\settings.json, returns null if not found/unreadable.
        /// </summary>
        public static string? TryReadSavedLanguage()
        {
            try
            {
                var settingsPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "VoltManager", "settings.json");
                if (!File.Exists(settingsPath)) return null;
                return ParseSavedLanguage(File.ReadAllText(settingsPath));
            }
            catch { /* best-effort */ }
            return null;
        }

        internal static string? ParseSavedLanguage(string json)
        {
            try
            {
                if (string.IsNullOrEmpty(json)) return null;
                // Timeout esplicito per evitare backtracking su settings.json anomali (S6444).
                var match = Regex.Match(
                    json,
                    "\"language\"\\s*:\\s*\"(?<lang>[^\"]*)\"",
                    RegexOptions.IgnoreCase,
                    TimeSpan.FromSeconds(1));
                if (!match.Success) return null;
                var val = match.Groups["lang"].Value;
                return string.IsNullOrEmpty(val) ? null : val;
            }
            catch (RegexMatchTimeoutException)
            {
                return null;
            }
        }

        private static bool IsSupported(string? code)
        {
            var n = Normalize(code);
            return n == "it" || n == "en" || n == "zh" || n == "es";
        }

        private static string Normalize(string? code)
        {
            if (string.IsNullOrWhiteSpace(code)) return "en";
            var trimmed = code!.Trim().Replace('_', '-');
            if (trimmed.StartsWith("it", StringComparison.OrdinalIgnoreCase)) return "it";
            if (trimmed.StartsWith("en", StringComparison.OrdinalIgnoreCase)) return "en";
            if (trimmed.StartsWith("zh", StringComparison.OrdinalIgnoreCase)) return "zh";
            if (trimmed.StartsWith("es", StringComparison.OrdinalIgnoreCase)) return "es";
            return "";
        }
    }
}
