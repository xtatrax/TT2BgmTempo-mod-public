# TT2 BGM Tempo

**実験版 0.2.3**　｜　Lobotomy Corporation 用の非公式MOD　
 - 作者 xtatrax
 - prompter  xtatrax
 - generator chatgpt-cedex 

管理中にTT2の速度を変えると、対応するBGMも **等速・1.5倍・2倍** に切り替わります。音程を保つために音声の長さを調整します。効果音・セリフやゲームの進行速度は変更しません。

このプロジェクトは全面的にAIを使って作成しています。Project Moon や各ツールの開発元による公認・監修はありません。

## 使う前に

- 実行には手元の [Lobotomy Corporation](https://store.steampowered.com/app/568220/) と、[Harmony](https://github.com/pardeike/Harmony) を読み込むBaseMod互換環境が必要です。開発時の構成は [LMM 1.3.9](https://github.com/LobotomyBaseMod/LMM/releases/tag/Update1.3.9) と Harmony 1.0.9.1 です。別のHarmonyを重ねて導入しないでください。
- MODはHarmonyを使い、実行中のゲームのBGM再生処理を変更します。ゲームファイルへのパッチや音声の書き出し、セーブの読み書き、外部通信は行いません。ローダーの動作は別です。
- **0.2.3はゲーム内での再生と聴感が未確認です。** 導入前に[動作と制限](#動作と制限)と[利用上の注意と権利](#利用上の注意と権利)をご確認ください。

## 導入と取り外し

1. ゲームを終了し、ゲーム本体・既存のMOD・セーブデータをバックアップします。
2. 配布用の `TT2BgmTempo-v0.2.3.zip` をゲームフォルダーの外に展開します。更新時は旧版のDLLをゲームフォルダーの外に退避してください。
3. 展開した `TT2BgmTempo` フォルダーを `LobotomyCorp_Data/BaseMods/` 直下にコピーします。自分でビルドした場合は、同じ配置になるように `dist/BgmTempo.dll` をコピーします。
4. ゲームを起動し、管理中にTT2の速度を切り替えます。専用の設定画面はありません。

```text
LobotomyCorp_Data/
└── BaseMods/
    └── TT2BgmTempo/
        └── BgmTempo.dll
```

取り外す場合はゲームを終了し、このMODのDLLだけを取り除きます。ほかのMODやローダーを含むフォルダー全体を削除しないでください。

配布用ZIPにはこのMODのDLLとREADMEが入っています。Gitのソースアーカイブにはビルド済みDLLは含まれません。どちらにもゲーム本体、楽曲、録音、ローダー、Harmonyは同梱していません。

## 動作と制限

- 倍速で曲が始まるときは、冒頭約250ミリ秒を先に変換し、続きを再生しながら準備します。等速の間も両倍率を準備します。同じ曲での倍率変更では、曲の進行割合を引き継ぎ、約80ミリ秒かけて音を重ねます。
- 対象は `BgmManager.audioSource` で再生される、PCMを読み取れる曲です。圧縮状態で保持される曲、ストリーミング曲、変換に失敗した曲は等速で再生します。ポーズ中や停止中の音源は、再生が戻るまで切り替えません。
- 処理が間に合わないと、冒頭が等速になったり、切り替えが遅れたり、短い音切れが出たりする場合があります。打楽器などは音の質感が変わることがあります。
- 変換用のメモリはコントローラーごとに最大4曲、見積もり384 MiBまで予約します。ゲーム全体の使用量はこれを超えます。長い曲の初回変換では一時的に描画が止まる可能性があります。

## ソースからのビルド

Bashと.NET SDKが必要です。Linux上の.NET SDK 10で確認しています。ゲームのインストール先は、`LobotomyCorp_Data` が入っているフォルダーを指定します。パスに空白がある場合も引用符で囲みます。

```bash
bash build.sh "/path/to/LobotomyCorp"
```

環境変数 `LOBOTOMY_GAME_DIR` に同じフォルダーを設定した場合は `bash build.sh` だけで実行できます。スクリプトは手元の `LobotomyCorp_Data/Managed` 内のDLLを参照して `src/Plugin.cs` と `src/Tempo.cs` をコンパイルします。出力は `dist/BgmTempo.dll` です。自動インストールは行いません。

## テストと確認範囲

```bash
bash test.sh
```

テストにはBash、.NET SDKとMonoが必要です。Monoの参照DLLが標準の場所にない場合は、`MONO_REFERENCE_DIR` に `mscorlib.dll`、`System.dll`、`System.Core.dll` のあるフォルダーを指定してください。合成音とUnity・Harmonyの代用クラスを使うため、ゲーム本体や楽曲は不要です。

0.2.3ではホストテスト280項目が通過しました。開発時に実配布のHarmony 1.0.9.1とUnityの代用クラスでも、最初の再生から選択倍率になることを確認しました。旧版のゲーム内確認には、ローダーに互換修正を加えた環境を使用しました。その修正は含まれません。

問題の切り分けには、Unityログで `[BgmTempo]` の付いた行を確認してください。初期化時は `Initialized`、冒頭の準備時は `Primed`、対象外の曲は `Skipping` と表示されます。報告時はゲームとローダーのバージョン、曲の切り替わり方、選択倍率、該当するログの抜粋を添え、ユーザー名や個人用のパスを伏せてください。

## 利用上の注意と権利

『Lobotomy Corporation』では、開発元が[ファン制作の日本語MOD](https://store.steampowered.com/news/posts/?appids=568220&enddate=1488187594)を紹介し、[職員の外見を変更するMODの作成手順](https://store.steampowered.com/news/posts/?appids=568220&enddate=1524302807&feed=steam_community_announcements)を案内しています。どちらの案内も、Harmonyを使ったBGM再生処理の変更には触れていません。

Project Moon は『Limbus Company』のニュース欄に掲載した[2025年9月の二次創作ガイドライン改定予告](https://store.steampowered.com/news/app/1973530/view/525355229451911687?l=japanese)で、ゲームクライアントの改変を問題例に挙げています。予告はProject Moon作品全般に言及していますが、『Lobotomy Corporation』のMODへの適用範囲は明記していません。[『Limbus Company』の利用規約](https://limbuscompany.jp/terms-of-service/)を『Lobotomy Corporation』にも適用するとの記載は確認できていません。

この方式のMODの利用・配布を個別に許可または禁止する公式の記載は確認できていません。[『Lobotomy Corporation』の二次創作ガイド](https://steamcommunity.com/app/568220/discussions/0/2828702373002050715/)と[Steam利用規約](https://store.steampowered.com/subscriber_agreement/?l=japanese)をご確認ください。

ゲーム、音源、外部ライブラリなどの権利は各権利者に帰属します。このリポジトリにはソースコードの再利用・再配布を許諾するライセンスを設定していません。
