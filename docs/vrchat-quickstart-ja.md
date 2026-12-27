# はじめてのOscForge：ボタン1つでVRChatを操作する

Seeed XIAO ESP32C3につないだボタンで、Windows版VRChatのジャンプを試します。
OscForge DesktopがUSBでボタンの状態を受け取り、同じPC上のVRChatにOSCを送ります。
XIAOのWi-Fi設定、Unity、アバター改変、プログラミングは不要です。

## 用意するもの

- VRChatが動くWindows 11 x64 PC。デスクトップモードで試せます。Quest単体での手順ではありません。
- **Seeed XIAO ESP32C3**。XIAO ESP32S3や他のESP32ボードへ、この手順で書き込まないでください。対応していないファームの書き込みが発生し予期せぬデバイスの破損を招く可能性があります。
- データ通信対応のUSBケーブルと、書き込みツールをダウンロードするためのインターネット接続。
- 押している間だけ導通するボタン（タクトスイッチなど）、配線、必要に応じてブレッドボード。

## 1. ボードにファームウェアを書き込む

1. [GitHub Releases](https://github.com/awaselab/OscForge/releases)から、使いたいバージョンの**Assets**にある `OscForge-Desktop-win-x64.zip` をダウンロードします。
2. ZIPをすべて展開し、展開先の `OscForge.Desktop.exe` を起動します。
3. XIAOをUSBでつなぎ、上部の **Refresh ports** を押し、増えた `COM` ポートを選びます。**Firmware** を開きます。この時点では **Connect** は不要です。
4. ボードが **XIAO ESP32C3** であることと、既存のファームウェア（自作スケッチを含む）が置き換わることを確認して、確認欄にチェックを入れます。通常は **Erase all flash first** をオフのままにします。**Write firmware** を押し、完了するまでUSBケーブルを抜かないでください。

## 2. ボタンを配線し、GPIOを設定する

書き込みが完了したらUSBを抜き、XIAOの **D1（GPIO 3）** と **GND** の間にボタンをつなぎます。
ボード上の印字は **D1** です。`3V3` や `5V` にはつなぎません。
4本足のタクトスイッチは、押していないときに導通しない2本を使います。

```text
XIAO D1 (GPIO 3) ---- [ボタン] ---- XIAO GND
```

1. USBをつなぎ直し、**Refresh ports** でポートを更新します。書き込み前と番号が変わることがあります。正しいポートを選んで **Connect** を押します。
2. **GPIO** で **Read from device** を押し、**Templates** の **Button** を選びます。
3. 追加された行に、次の値を設定します。

   | 画面の項目 | 設定 |
   | --- | --- |
   | Mode | Digital input |
   | GPIO pin | D1（GPIO 3） |
   | Input pull | Pull up |
   | Invert signal | **Invert** にチェック |
   | Sent value | **Integer**（Booleanではなく整数） |
   | Debounce (ms) | `20` |
   | Sample interval (ms) | `0`（状態が変わったときだけ送信） |
   | OSC path | `/input/Jump`（大文字・小文字も含めてそのまま） |

4. **Save to device** を押します。保存するとボードのGPIO設定一覧が置き換わるので、既存の設定がある場合は読み込んだ行を残してください。

## 3. VRChatで試す

1. 同じPCのVRChatで、**アクションメニュー（円形メニュー） → OSC → Enabled（有効）** をオンにします。
2. OscForge Desktopの **Monitor** を開きます。**Relay target** を **Manual host and port** にし、**Host** に `127.0.0.1`、**Port** に `9000` を設定します。VRChatのOSC受信ポートを起動オプションで変えている場合は、その番号を使います。
3. **Start USB relay** を押します。**Start monitor** や **Start Wi-Fi relay** ではありません。この使い方ではOscForge Desktopを開いたまま、USBもつないでおきます。
4. VRChatのワールド内でメニューを閉じ、ボタンを押して離します。**Monitor** の `/input/Jump` が押したとき `1`、離したとき `0` になり、VRChatでジャンプできれば成功です。VRChatは、次のジャンプの前に解放の `0` が届く必要があります。

## うまくいかないとき

| 症状 | 確認すること |
| --- | --- |
| Windowsが起動時に警告を出す | 初回起動ではMicrosoft Defender SmartScreenの警告が出る場合があります。公式のGitHub Releasesから入手したZIPか確認してください。配布元が分からない実行ファイルは開かず、管理されたPCでは組織のルールに従ってください。 |
| `COM` ポートが出ない | データ通信対応のUSBケーブルかを確認し、別のUSBポートを試して **Refresh ports** を押します。他のシリアルツールは閉じます。 |
| 書き込みに失敗する | USBを抜き、XIAOの **BOOT** を押したままUSBを挿し、BOOTを離します。**Refresh ports** で書き込み用ポートを選び直し、**Board is already in BOOT download mode** にチェックして再試行します。全消去は不要です。書き込み後もポートが戻らなければ、BOOTを押さずにRESETまたはUSBの挿し直しをします。 |
| **Monitor** に値が出ない | **Connect** と **Start USB relay**、GPIOの **Save to device**、D1とGNDの配線を確認します。この例は、押すか離すまで値を送りません。 |
| 値は変わるが、VRChatが反応しない | OSCが有効か、送信先が `127.0.0.1:9000` か、`/input/Jump` が整数の `1` と `0` になっているかを確認します。VRChatの **OSC Debug** で受信を確認できます。 |
| USBを挿し直したら動かない | **Connect** し直してから **Start USB relay** を押します。中継は自動再開しません。押したまま切れた場合は、再開後にボタンを押して離し、`0` を送り直します。 |

別の操作を割り当てるには [VRChat公式のOSC入力一覧](https://docs.vrchat.com/docs/osc-as-input-controller)を参照してください。Wi-Fi中継、他のGPIOモード、アバターパラメーターなどは[英語版ユーザーガイド](user-guide.md)と[仕様](specification.md)で説明しています。
