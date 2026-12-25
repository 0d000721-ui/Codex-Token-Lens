using System.Collections.Generic;

internal static class NativeText
{
    private static readonly Dictionary<string, string[]> Labels = new Dictionary<string, string[]>
    {
        { "Codex 用量", new[] { "Codex 用量", "Codex Token Lens", "Codex Token Lens", "Codex Token Lens" } },
        { "Codex 用量 · 安装与管理", new[] { "Codex 用量 · 安裝與管理", "Codex Token Lens · Settings", "Codex Token Lens · 設定", "Codex Token Lens · 설정" } },
        { "Codex 用量 · 操作未完成", new[] { "Codex 用量 · 操作未完成", "Codex Token Lens · Operation incomplete", "Codex Token Lens · 操作未完了", "Codex Token Lens · 작업 미완료" } },
        { "程序组件缺失 ", new[] { "缺少程式元件 ", "Missing component: ", "必要なコンポーネントがありません: ", "누락된 구성 요소: " } },
        { "无法载入 ", new[] { "無法載入 ", "Could not load ", "読み込めません: ", "불러오지 못한 항목: " } },
        { "WebView2 无法打开看板，资源正被占用（0x800700AA）。请关闭正在运行的看板后重试。\n看板路径 ", new[] { "WebView2 無法開啟儀表板，資源使用中（0x800700AA）。請關閉正在執行的儀表板後再試一次。\n儀表板路徑 ", "WebView2 could not open the dashboard because a resource is in use (0x800700AA). Close the running dashboard and try again.\nDashboard path: ", "リソースが使用中のため、WebView2 でダッシュボードを開けません（0x800700AA）。実行中のダッシュボードを閉じて再試行してください。\nダッシュボードのパス: ", "리소스가 사용 중이어서 WebView2에서 대시보드를 열 수 없습니다(0x800700AA). 실행 중인 대시보드를 닫고 다시 시도하세요.\n대시보드 경로: " } },
        { "\n数据目录 ", new[] { "\n資料目錄 ", "\nData folder: ", "\nデータフォルダー: ", "\n데이터 폴더: " } },
        { "无法启动界面，请检查 Microsoft Edge WebView2 运行时。\n", new[] { "無法啟動介面，請檢查 Microsoft Edge WebView2 執行階段。\n", "Could not start the interface. Check the Microsoft Edge WebView2 Runtime.\n", "画面を開けません。Microsoft Edge WebView2 ランタイムを確認してください。\n", "화면을 열 수 없습니다. Microsoft Edge WebView2 런타임을 확인하세요.\n" } },
        { "无法打开卡片设置。请重新运行安装程序，然后重试。", new[] { "無法開啟卡片設定。請重新執行安裝程式後再試一次。", "Could not open card settings. Run the installer again and retry.", "カード設定を開けません。インストーラーを再実行してからもう一度お試しください。", "카드 설정을 열 수 없습니다. 설치 프로그램을 다시 실행한 후 재시도하세요." } },
        { "CSV 表格 (*.csv)|*.csv", new[] { "CSV 表格 (*.csv)|*.csv", "CSV files (*.csv)|*.csv", "CSV ファイル (*.csv)|*.csv", "CSV 파일 (*.csv)|*.csv" } },
        { "Codex用量-", new[] { "Codex用量-", "Codex-Usage-", "Codex使用量-", "Codex사용량-" } },
        { "CSV 保存失败", new[] { "CSV 儲存失敗", "Could not save CSV", "CSV の保存に失敗しました", "CSV 저장 실패" } },
        { "用量卡选项无效。", new[] { "用量卡選項無效。", "Invalid usage card options.", "使用量カードのオプションが無効です。", "사용량 카드 옵션이 올바르지 않습니다." } },
        { "发现重复或不完整的用量卡标记，已停止。请检查 ", new[] { "發現重複或不完整的用量卡標記，已停止操作。請檢查 ", "Stopped because a usage card marker is duplicated or incomplete. Check ", "使用量カードのマーカーが重複または欠落しているため中止しました。確認してください: ", "사용량 카드 표시가 중복되거나 불완전해 중단했습니다. 확인할 항목: " } },
        { "为避免写到链接目标，已停止。请检查 ", new[] { "為避免寫入連結目標，已停止操作。請檢查 ", "Stopped to avoid writing to a link target. Check ", "リンク先への書き込みを防ぐため中止しました。確認してください: ", "링크 대상에 쓰지 않도록 중단했습니다. 확인할 항목: " } },
        { "文件正在被其他程序修改，请稍后重试。\n", new[] { "其他程式正在修改檔案，請稍後再試。\n", "Another program is changing the file. Try again later.\n", "別のプログラムがファイルを変更中です。しばらくしてから再試行してください。\n", "다른 프로그램이 파일을 수정 중입니다. 잠시 후 다시 시도하세요.\n" } },
        { "校验失败 ", new[] { "驗證失敗 ", "Verification failed: ", "検証に失敗しました: ", "검증 실패: " } },
        { "部分文件未能自动恢复，请检查备份 ", new[] { "部分檔案無法自動還原，請檢查備份 ", "Some files could not be restored automatically. Check the backup at ", "一部のファイルを自動復元できませんでした。バックアップを確認してください: ", "일부 파일을 자동으로 복원하지 못했습니다. 백업을 확인하세요: " } },
        { "操作未完成，已撤回本次更改。\n", new[] { "操作未完成，已復原本次變更。\n", "The operation failed. Changes were rolled back.\n", "操作を完了できなかったため、変更を元に戻しました。\n", "작업을 완료하지 못해 변경 사항을 되돌렸습니다.\n" } },
        { "未能打开 ChatGPT，请确认已安装桌面端后重试。", new[] { "無法開啟 ChatGPT，請確認已安裝桌面版後再試一次。", "Could not open ChatGPT. Check that the desktop app is installed and try again.", "ChatGPT を開けません。デスクトップアプリがインストールされていることを確認して再試行してください。", "ChatGPT를 열 수 없습니다. 데스크톱 앱이 설치되어 있는지 확인하고 다시 시도하세요." } },
        { "用量卡尚未安装或文件不完整，请先运行安装程序。", new[] { "用量卡尚未安裝或檔案不完整，請先執行安裝程式。", "The usage card is missing or incomplete. Run the installer first.", "使用量カードが未インストールか、ファイルが不足しています。先にインストーラーを実行してください。", "사용량 카드가 설치되지 않았거나 파일이 누락되었습니다. 먼저 설치 프로그램을 실행하세요." } },
        { "安装记录无法识别。", new[] { "無法辨識安裝記錄。", "Unrecognized installation record.", "インストール記録を認識できません。", "설치 기록을 인식할 수 없습니다." } },
        { " 需要本机绝对路径。", new[] { " 需要本機絕對路徑。", " requires an absolute local path.", " にはローカルの絶対パスが必要です。", " 항목에는 로컬 절대 경로가 필요합니다." } },
        { "安装包缺少组件 ", new[] { "安裝套件缺少元件 ", "Missing installer component: ", "インストーラーに必要なコンポーネントがありません: ", "설치 패키지에서 누락된 구성 요소: " } },
        { "透明度范围为 0 至 95。", new[] { "透明度範圍為 0 至 95。", "Transparency must be between 0 and 95.", "透明度は 0～95 の範囲で指定してください。", "투명도는 0에서 95 사이로 설정하세요." } },
        { "未收到用量卡设置。", new[] { "未收到用量卡設定。", "No usage card settings received.", "使用量カードの設定を受信できませんでした。", "사용량 카드 설정을 받지 못했습니다." } },
        { "设置文件已更改，请重新打开安装包。", new[] { "設定檔已變更，請重新開啟安裝套件。", "The settings file changed. Reopen the installer.", "設定ファイルが変更されました。インストーラーを開き直してください。", "설정 파일이 변경되었습니다. 설치 프로그램을 다시 여세요." } },
        { "重新启动 DreamSkin 后应用新样式。", new[] { "重新啟動 DreamSkin 後套用新樣式。", "Restart DreamSkin to apply the new style.", "DreamSkin を再起動すると新しいスタイルが適用されます。", "새 스타일을 적용하려면 DreamSkin을 다시 시작하세요." } },
        { "未检测到此安装包管理的用量卡。", new[] { "未偵測到此安裝套件管理的用量卡。", "No usage card managed by this installer was found.", "このインストーラーが管理する使用量カードは見つかりませんでした。", "이 설치 프로그램에서 관리하는 사용량 카드가 없습니다." } },
        { "安装记录无法识别，已保留原文件。", new[] { "無法辨識安裝記錄，已保留原始檔案。", "Unrecognized installation record. Original files were kept.", "インストール記録を認識できないため、元のファイルを残しました。", "설치 기록을 인식할 수 없어 원본 파일을 유지했습니다." } },
        { " 重新启动 DreamSkin 后应用外观更改。", new[] { " 重新啟動 DreamSkin 後套用外觀變更。", " Restart DreamSkin to apply appearance changes.", " DreamSkin を再起動すると外観の変更が適用されます。", " 변경한 모양을 적용하려면 DreamSkin을 다시 시작하세요." } },
        { "已移除用量卡和配套看板。历史对话、用量快照及备份已保留。", new[] { "已移除用量卡和儀表板。已保留對話記錄、用量快照及備份。", "Usage card and dashboard removed. Chat history, usage snapshots and backups were kept.", "使用量カードとダッシュボードを削除しました。会話履歴、使用量のスナップショット、バックアップは残しました。", "사용량 카드와 대시보드를 제거했습니다. 대화 기록, 사용량 스냅샷 및 백업은 유지했습니다." } },
        { "\n已保留修改过的文件 ", new[] { "\n已保留修改過的檔案 ", "\nModified files kept: ", "\n変更済みのため残したファイル: ", "\n유지된 수정 파일: " } },
        { "、", new[] { "、", ", ", "、", ", " } },
        { " 已保留修改过的旧版看板。", new[] { " 已保留修改過的舊版儀表板。", " The modified older dashboard was kept.", " 変更済みの旧版ダッシュボードは残しました。", " 수정된 이전 버전의 대시보드는 유지했습니다." } },
        { " 对话卡需使用 Codex 内置或系统 Node.js。", new[] { " 對話卡需使用 Codex 內建或系統的 Node.js。", " The chat card requires Node.js from Codex or your system.", " 会話カードには Codex 内蔵またはシステムの Node.js が必要です。", " 대화 카드에는 Codex 내장 또는 시스템 Node.js가 필요합니다." } },
        { "用量卡已安装。", new[] { "用量卡已安裝。", "Usage card installed.", "使用量カードをインストールしました。", "사용량 카드를 설치했습니다." } },
        { "看板文件已更改，请重新运行安装包。", new[] { "儀表板檔案已變更，請重新執行安裝套件。", "The dashboard file changed. Run the installer again.", "ダッシュボードのファイルが変更されました。インストーラーを再実行してください。", "대시보드 파일이 변경되었습니다. 설치 프로그램을 다시 실행하세요." } },
        { "不支持的参数 ", new[] { "不支援的參數 ", "Unsupported argument: ", "未対応の引数: ", "지원하지 않는 인수: " } },
        { "当前配置下用量卡尚未安装或文件不完整。请先在托盘菜单中选择「退出托盘」，再运行安装程序。", new[] { "目前設定下用量卡尚未安裝或檔案不完整。請先在系統匣選單選取「結束常駐」，再執行安裝程式。", "The usage card is missing or incomplete for this configuration. Select “Exit” in the tray menu, then run the installer.", "現在の構成では使用量カードが未インストールか、ファイルが不足しています。トレイメニューで「終了」を選択してからインストーラーを実行してください。", "현재 구성에서 사용량 카드가 설치되지 않았거나 파일이 누락되었습니다. 트레이 메뉴에서 ‘종료’를 선택한 후 설치 프로그램을 실행하세요." } },
        { "安装管理器已在运行，请先在托盘菜单中选择「退出托盘」。", new[] { "安裝管理員已在執行，請先在系統匣選單選取「結束常駐」。", "The installer is already running. Select “Exit” in the tray menu first.", "インストーラーはすでに実行中です。先にトレイメニューで「終了」を選択してください。", "설치 관리자가 이미 실행 중입니다. 먼저 트레이 메뉴에서 ‘종료’를 선택하세요." } },
        { "移除对话用量卡和配套看板？历史对话和快照将保留。", new[] { "要移除對話用量卡和儀表板嗎？對話記錄和快照將會保留。", "Remove the usage card and dashboard? Chat history and snapshots will be kept.", "会話の使用量カードとダッシュボードを削除しますか？会話履歴とスナップショットは残ります。", "대화 사용량 카드와 대시보드를 제거할까요? 대화 기록과 스냅샷은 유지됩니다." } },
        { "当前配置的管理窗口未就绪。如果另一配置正在运行，请先在托盘菜单中选择「退出托盘」。", new[] { "目前設定的管理視窗尚未就緒。若正在使用另一組設定，請先在系統匣選單選取「結束常駐」。", "Settings for this profile are unavailable. If another profile is running, select “Exit” in its tray menu first.", "このプロファイルの管理画面は準備中です。別のプロファイルを使用中の場合は、先にトレイメニューで「終了」を選択してください。", "이 프로필의 설정 창이 아직 준비되지 않았습니다. 다른 프로필이 실행 중이면 먼저 트레이 메뉴에서 ‘종료’를 선택하세요." } },
        { "上一次操作尚未完成，请稍后重试。", new[] { "上一個操作尚未完成，請稍後再試。", "The previous operation is still in progress. Try again shortly.", "前の操作が完了していません。しばらくしてから再試行してください。", "이전 작업이 아직 진행 중입니다. 잠시 후 다시 시도하세요." } },
        { "看板窗口尚未就绪，请稍后重试。", new[] { "儀表板視窗尚未就緒，請稍後再試。", "The dashboard is not ready yet. Try again shortly.", "ダッシュボードの準備中です。しばらくしてから再試行してください。", "대시보드가 아직 준비되지 않았습니다. 잠시 후 다시 시도하세요." } },
        { "未检测到 DreamSkin 样式文件，无法应用透明度。", new[] { "找不到 DreamSkin 樣式檔案，無法套用透明度。", "Couldn’t apply transparency because the DreamSkin style file is missing.", "DreamSkin のスタイルファイルが見つからないため、透明度を適用できません。", "DreamSkin 스타일 파일을 찾을 수 없어 투명도를 적용할 수 없습니다." } },
        { "管理窗口尚未就绪，请稍后重试。", new[] { "管理視窗尚未就緒，請稍後再試。", "The settings window is not ready yet. Try again shortly.", "管理画面の準備中です。しばらくしてから再試行してください。", "관리 창이 준비되지 않았습니다. 잠시 후 다시 시도하세요." } },
        { "用量卡已安装。管理窗口无法加载，请检查 Edge WebView2 运行时。\n\n", new[] { "用量卡已安裝。無法載入管理視窗，請檢查 Edge WebView2 執行階段。\n\n", "Usage card installed. The settings window could not load. Check the Edge WebView2 Runtime.\n\n", "使用量カードをインストールしました。管理画面を読み込めません。Edge WebView2 ランタイムを確認してください。\n\n", "사용량 카드를 설치했습니다. 관리 창을 불러오지 못했습니다. Edge WebView2 런타임을 확인하세요.\n\n" } },
        { "卡片设置", new[] { "卡片設定", "Card settings", "カード設定", "카드 설정" } },
        { "显示管理窗口", new[] { "顯示管理視窗", "Show settings window", "管理画面を表示", "관리 창 표시" } },
        { "打开用量看板", new[] { "開啟用量儀表板", "Open usage dashboard", "使用量ダッシュボードを開く", "사용량 대시보드 열기" } },
        { "进入 ChatGPT", new[] { "開啟 ChatGPT", "Open ChatGPT", "ChatGPT を開く", "ChatGPT 열기" } },
        { "退出托盘", new[] { "結束常駐", "Exit", "終了", "종료" } },
        { "页面加载超时", new[] { "頁面載入逾時", "Page load timed out", "ページの読み込みがタイムアウトしました", "페이지 로드 시간 초과" } },
        { "卡片设置无效，请检查透明度和显示选项。", new[] { "卡片設定無效，請檢查透明度和顯示選項。", "Invalid card settings. Check transparency and display options.", "カード設定が無効です。透明度と表示オプションを確認してください。", "카드 설정이 올바르지 않습니다. 투명도와 표시 옵션을 확인하세요." } },
        { "未标注", new[] { "未標註", "Unspecified", "未指定", "미지정" } },
        { "未命名会话", new[] { "未命名對話", "Untitled chat", "無題の会話", "제목 없는 대화" } },
        { "语言设置未保存，请重试。", new[] { "語言設定未儲存，請再試一次。", "Could not save the language setting. Try again.", "言語設定を保存できませんでした。もう一度お試しください。", "언어 설정을 저장하지 못했습니다. 다시 시도하세요." } },
    };

    public static string Get(string zh, string locale)
    {
        int index;
        switch (locale)
        {
            case "zh-TW": index = 0; break;
            case "en": index = 1; break;
            case "ja": index = 2; break;
            case "ko": index = 3; break;
            default: return zh;
        }
        string[] row;
        return zh != null && Labels.TryGetValue(zh, out row) ? row[index] : zh;
    }
}
