# 路線圖 (Roadmap)

SrcBox 致力於持續提升 IPTV 觀看體驗。本頁以目前版本 **v1.1.26** 為基準，隨產品演進持續更新；進行中與未來項目可能隨開發進度調整。

## <span style="font-size:1.2em">✨</span> 已完成

### 核心播放與回看

<span style="color:#22c55e">✔</span> **FCC 極速切台** - 毫秒級頻道切換，針對 IPTV 深度最佳化<br>
<span style="color:#22c55e">✔</span> **M3U 播放清單** - 支援本地/遠端清單、UTF-8/GB18030 編碼與 `#EXTINF` 擴充屬性<br>
<span style="color:#22c55e">✔</span> **M3U 二進位快取** - 以 ETag/Last-Modified 驗證，減少重複下載並加快播放清單載入<br>
<span style="color:#22c55e">✔</span> **EPG 電子節目單** - 解析 XMLTV（含 `.gz`），支援多來源漸進載入、智慧頻道匹配與多個節目單來源<br>
<span style="color:#22c55e">✔</span> **EPG 時間軸** - 底部控制列與全螢幕浮層顯示節目區段、播出進度及直播/回看/時移/預約狀態；懸停查看詳情，點擊節目或刻度跳轉，點擊直播狀態晶片回到直播<br>
<span style="color:#22c55e">✔</span> **回看節目** - 以模板產生回看網址，支援 Kodi/APTV 常用預設佔位符、回看格式預設與 `rtp2httpd` 回看；RTSP 單播回看支援拖曳進度<br>
<span style="color:#22c55e">✔</span> **時移** - 即時拖曳重看直播歷史，快進快退受限於節目邊界與目前緩衝區間<br>
<span style="color:#22c55e">✔</span> **HTTP/RTSP 請求標頭** - 自訂 User-Agent、Referer 與 Cookie；RTSP 支援 TCP/UDP/HTTP 隧道傳輸與標準認證<br>
<span style="color:#22c55e">✔</span> **字幕與音軌** - 切換內嵌字幕，設定偏好的音訊與字幕語言<br>
<span style="color:#22c55e">✔</span> **頻道管理** - 分組、搜尋、收藏、歷史、分組排序與 R/T 能力標示

### 播放最佳化與穩定性

<span style="color:#22c55e">✔</span> **硬體解碼** - D3D11VA/DXVA2/NVDEC/軟體解碼自動切換<br>
<span style="color:#22c55e">✔</span> **去交錯** - 針對 1080i/720i 最佳化，支援 yadif/bwdif 演算法與場序選擇<br>
<span style="color:#22c55e">✔</span> **音訊設定** - 音量增益、最大音量與音訊延遲<br>
<span style="color:#22c55e">✔</span> **倍速播放** - 時移、回看與點播支援 0.5×–5.0× 播放與音高校正；直播不提供倍速<br>
<span style="color:#22c55e">✔</span> **連線預熱** - 預先建立連線，加快換台速度<br>
<span style="color:#22c55e">✔</span> **啟動與弱網恢復** - 啟動穩定後恢復上次頻道；回看/時移無畫面時自動重建工作階段並重試；完整識別 `224.0.0.0/4` 組播位址，換台時釋放舊連線，單一來源失敗時重建一次<br>
<span style="color:#22c55e">✔</span> **播放記憶與防誤觸** - 分別記住上次使用的清單、每個清單最後播放的頻道及每個頻道選用的來源；支援單擊/雙擊換台，全螢幕下滑鼠靜止後自動隱藏游標<br>
<span style="color:#22c55e">✔</span> **診斷日誌** - 即時除錯視窗、各實例獨立的 mpv 日誌與輪替，以及 F1 一鍵匯出日誌包，方便排查播放問題

### 頻道瀏覽與多螢幕

<span style="color:#22c55e">✔</span> **播放器內頻道瀏覽** - 點擊頂欄「瀏覽」在目前播放區開啟六宮格（2×3）或九宮格（3×3）；可選擇瀏覽範圍與模式，點擊任一格立即播放對應頻道<br>
<span style="color:#22c55e">✔</span> **輪轉預覽** - 以單一預覽解碼器巡覽完整頻道清單，造訪過的格子保留最近畫面；每格停留 1–30 秒，失敗頻道依各自冷卻時間重試，全部失敗時回退為縮圖輪播；目前格子預設出聲並有獨立音量滑桿<br>
<span style="color:#22c55e">✔</span> **即時同看** - 每個可見格子獨立解碼並持續播放，畫面保持靜音；可選的懸停聲音僅為滑鼠停留的格子啟用獨立純音訊解碼器，移開即停止，具防抖且音量獨立<br>
<span style="color:#22c55e">✔</span> **頻道快照預覽** - 懸停頻道清單即可查看即時快照，可自訂預覽尺寸（需 rtp2httpd 支援 `X-Request-Snapshot`）<br>
<span style="color:#22c55e">✔</span> **多螢幕播放** - 4/6/9 螢幕同時觀看，數字鍵快速選擇

### 錄製與提醒

<span style="color:#22c55e">✔</span> **本地錄製** - 直接錄製到本地磁碟，提供錄製清單管理與完成通知<br>
<span style="color:#22c55e">✔</span> **WebDAV 上傳** - 錄製完成後自動上傳至 WebDAV 伺服器，具上傳佇列與失敗重試<br>
<span style="color:#22c55e">✔</span> **預約錄製** - 前台/後台模式，可自訂時長或預約自動停止<br>
<span style="color:#22c55e">✔</span> **節目預約提醒** - 節目到點彈出通知，支援僅提醒、自動播放策略與倒數提示

### 點播資源

<span style="color:#22c55e">✔</span> **自訂點播來源聚合** - 使用者可自行新增 AppleCMS JSON/XML 站點，跨站聚合搜尋、分類篩選、分頁、去重與多線路選集<br>
<span style="color:#22c55e">✔</span> **豆瓣評分與中繼資料** - 評分、類型、地區、導演、演員與簡介；支援直連或自訂資料/海報代理，海報載入失敗時自動回退原始圖片<br>
<span style="color:#22c55e">✔</span> **分類與榜單** - 動態站點分類與豆瓣電影 Top 250；榜單卡片回到搜尋，在已設定站點查找片名，不會自動播放<br>
<span style="color:#22c55e">✔</span> **觀看歷史與續播** - 海報卡片顯示觀看進度、集數、更新日期與簡介；支援多站點與多線路回退、分集續播與瀏覽器備援<br>
<span style="color:#22c55e">✔</span> **點播播放增強** - 0.5×–5.0× 倍速、可選自動播放下一集、上一集/下一集，以及依劇集記住跳過片頭/片尾的設定<br>
<span style="color:#22c55e">✔</span> **預設關閉與安全邊界** - 點播預設關閉，啟用前需確認風險須知；預設以瀏覽器開啟來源站點頁面，內建直連播放需明確選擇合法來源；專案不內建、不提供、不推薦任何採集站

### 介面與互動

<span style="color:#22c55e">✔</span> **深色/淺色主題** - 適配 Windows 10/11，全螢幕與各浮層使用一致的配色<br>
<span style="color:#22c55e">✔</span> **單視窗全螢幕** - 主視窗自行進入全螢幕，懸浮控制列、EPG 時間軸、抽屜等浮層仍可使用<br>
<span style="color:#22c55e">✔</span> **側邊抽屜** - 右側頻道清單、左側 EPG，以及可依需求展開的點播資源抽屜<br>
<span style="color:#22c55e">✔</span> **精簡模式** - 適合較小畫面的緊湊視窗配置<br>
<span style="color:#22c55e">✔</span> **系統匣** - 常駐圖示提供快速操作，並記住關閉視窗的選擇<br>
<span style="color:#22c55e">✔</span> **快捷鍵** - 完整的鍵盤快捷鍵與內建說明視窗<br>
<span style="color:#22c55e">✔</span> **播放資訊浮層** - 在標題列與畫面上方顯示播放類型、頻道/片名、節目/集數與來源；可設定定時隱藏、總是顯示或總是隱藏

### 遠端控制與語音

<span style="color:#22c55e">✔</span> **Web 遠端控制** - 提供標準遙控盤與完整控制介面，可操作播放、頻道、EPG、來源、預約與錄製，並記住所選版面<br>
<span style="color:#22c55e">✔</span> **HTTPS 與 PWA** - 同一連接埠同時提供 HTTP 與 HTTPS，內建自簽憑證自動簽發與續期；頁面可安裝至手機主畫面並獨立執行。參見 [HTTPS 與憑證](./web-remote#https-與憑證)<br>
<span style="color:#22c55e">✔</span> **手機本機離線語音控制** - 下載可選離線模型後，手機遙控端上傳分片的麥克風錄音在本機辨識；以自然語言換台、調整音量、控制播放、查詢 EPG 或依日期時間回看節目，並以語音回覆；音訊與辨識結果都不上傳雲端<br>
<span style="color:#22c55e">✔</span> **Siri 與 Android 助理整合** - 內建本機 `/api/voice` 端點，Apple 捷徑或 Android 助理/自動化應用可傳送自然語言語句或固定動作並取得可朗讀的結果；語音語法包可獨立更新與驗證<br>
<span style="color:#22c55e">✔</span> **多語言** - 簡體中文、繁體中文、English、Русский

### 閘道發現與來源管理

<span style="color:#22c55e">✔</span> **區網閘道發現** - 頂欄「發現」掃描私有網段與常見連接埠，識別 `rtp2httpd` 與 OmniIPTV_Engine，驗證 M3U 可播放後匯入為一般遠端來源；支援手動輸入位址與重新掃描<br>
<span style="color:#22c55e">✔</span> **閘道憑證保護** - 受保護的 `rtp2httpd` 個別驗證，access token 可加密儲存，憑證不進入日誌與播放清單快取；不索取 OmniIPTV 管理員 token<br>
<span style="color:#22c55e">✔</span> **來源健康檢測** - 背景 HTTP HEAD 探測，即時顯示來源健康狀態<br>
<span style="color:#22c55e">✔</span> **來源狀態指示器** - 頻道清單中的綠色/紅色橢圓讓健康來源一目了然<br>
<span style="color:#22c55e">✔</span> **右鍵來源功能表** - 查看所有來源的健康狀態與延遲，並手動切換來源<br>
<span style="color:#22c55e">✔</span> **自動容錯切換** - 主來源失敗時自動切換至下一個來源或健康備用來源

## <span style="font-size:1.2em">🚧</span> 進行中

<span style="color:#f59e0b">⚙</span> **預約通知進場動效** - 在現有淡出基礎上補齊淡入與滑入的進場動效

## <span style="font-size:1.2em">📌</span> 未來計劃

<span style="color:#6b7280">○</span> **RSS 點播來源** - 讓使用者設定的 RSS 摘要參與點播搜尋與瀏覽；目前版本標示為尚未支援<br>
<span style="color:#6b7280">○</span> **雲端錄製 (PVR)** - 直接錄製節目到遠端儲存<br>
<span style="color:#6b7280">○</span> **擴充回看模板** - 支援 `{catchup-id}` 等更多供應商佔位符，提升回看服務相容性<br>
<span style="color:#6b7280">○</span> **播放鏈路最佳化** - 進一步降低換台延遲，提升弱網與高負載下的穩定性<br>
<span style="color:#6b7280">○</span> **測試體系擴展** - 繼續補齊播放狀態機、錄播索引、EPG 同步等相關單元測試<br>
<span style="color:#6b7280">○</span> **錄播體驗增強** - 改善錄製中資訊同步、遠端中繼資料一致性與跨裝置管理
