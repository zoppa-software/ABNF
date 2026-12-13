# ABNF パーサー設計書

## 目的と公開 API

ABNF 文法を文字列として受け取り、規則と式の構文木に変換する C# ライブラリです。構文木を使ってバイト列を照合し、一致した規則ごとのバイト範囲を取得できます。

ライブラリのターゲットは `netstandard2.0` です。ビルドには .NET 10 SDK を使用し、ライブラリの言語バージョンは C# 12 に固定しています。公開 API の `ReadOnlyMemory<byte>` には `System.Memory` 4.6.3 を使用します。テストとコンソールの使用例は `net10.0` を対象とします。.NET Framework 4.8 のプロジェクトからはライブラリを参照できます。以下の使用例は生文字列リテラルとトップレベルステートメントを使っています。

`AbnfParser.Parse(string source)` は `IReadOnlyList<AbnfRule>` を返します。規則は入力順に並び、各規則は名前（`Name`）、追加定義の有無（`IsIncremental`）、右辺の式（`Expression`）を持ちます。`=` は通常の定義、`=/` は追加定義です。追加定義も独立した要素として返り、規則名の綴りは入力のまま保持されます。

```csharp
using Abnf;

var rules = AbnfParser.Parse("""
    word = 1*3(ALPHA / DIGIT) ["-"] / "?"
    word =/ SP
    """);
```

この例では 2 件の規則が返ります。1 件目の右辺は、英字または数字の 1〜3 回の反復に省略可能なハイフンを続ける選択肢と、文字列 `"?"` に一致する選択肢を持ちます。2 件目には `IsIncremental = true` が設定され、右辺には `SP` への参照が格納されます。

## バイト列の解析

`AbnfByteParser` に `AbnfParser.Parse` の結果を渡し、`Parse(string ruleName, ReadOnlyMemory<byte> source)` で開始規則と入力を指定します。

```csharp
using Abnf;

var rules = AbnfParser.Parse("""
    packet = tag payload
    tag = %xA5
    payload = 2OCTET
    """);
var parser = new AbnfByteParser(rules);
byte[] bytes = [0xA5, 0x00, 0xFF];
var match = parser.Parse("packet", bytes);
```

`match` は長さ 3 の `packet` を表します。その `Children` には、オフセット 0・長さ 1 の `tag` とオフセット 1・長さ 2 の `payload` が照合順に入ります。`Offset` と `Length` の単位はバイトで、オフセットは 0 始まりです。入力全体に一致する経路があれば、そのうちの 1 件を木として返します。一致する経路がなければ `null` を返します。入力を進めず反復の下限を満たすために使った一致は、子の一覧から省略します。

バイト列の解析時は規則名の大小文字を区別せず、先に読み込んだ通常定義に追加定義の選択肢を加えます。明示的な定義がない基本規則は組み込みの定義で補います。文字列の大小文字を区別しない照合は ASCII に対して行います。数値終端の単一値は 1 バイト、値の列は連続するバイト列と比較します。範囲は 1 バイトと比較するため、たとえば `%xFE-100` は `FE` と `FF` に一致します。

### 照合候補の管理

- 規則と開始位置の組み合わせごとに状態を作り、到達した終了位置ごとに最初の一致を保持します。参照先に新しい終了位置が見つかると参照元を評価待ちのキューに入れるため、左再帰でも既知の一致から候補を広げられます。自己参照では、列挙を始める時点で確定した件数までを追加順に読み取ります。
- 連結では直前の候補の終了位置から次の要素を照合します。終了位置が同じ候補は最初の 1 件を残し、要素間で候補リストと重複確認用の集合を再利用します。
- 反復では入力を進めた回数と、空一致で下限を補えるかを経路ごとに管理します。次の反復には入力が進む経路を渡すため、上限なしの反復でも同じ位置にとどまり続けることを防げます。
- 経路の連結では既存の子の列を共有します。一致結果の `Children` は、要素を初めて取得または列挙するときに配列化します。
- 文法から読み込んだ数値の単一値と列は、各値がバイト範囲内なら照合用のバイト列に変換して保持します。呼び出し元が作った数値式の値の列は、照合時点の内容を使います。

### 照合範囲の絞り込みと差分評価

`Parse` は呼び出しごとに `MatchSession` を作ります。セッションは入力、規則ごとの候補、評価待ちキューを保持し、開始規則が入力末尾まで到達したときに一致結果を返します。開始規則の構造から必要な照合範囲を特定できる場合は、キューによる通常の照合に先立って次の処理を試みます。

- 固定幅の前置・後置要素がある場合、それぞれの幅から、間の反復や右再帰が一致すべき範囲を計算します。
- 2 つの上限付きフィールドを区切る位置が一意で、最初のフィールドが区切りをまたがない場合は、各フィールドの範囲を個別に照合します。
- 上限付き反復では、残り回数をすべて最大幅で進めても要求された終了位置に届かない候補を省きます。

通常の照合では、差分処理の対象となる規則参照に追加候補が見つかったとき、連結や反復の再開位置を記録します。反復で以前の経路より先に選ばれる候補が現れる場合は、影響を受けた位置以降を探索し直し、候補の順序を保ちます。高速化の適用条件を満たさない文法は、規則と位置ごとの候補を使って照合します。

## データモデル

各式は `AbnfExpression` を継承するレコードです。

| 型 | 入力例 | 保持する情報 |
| --- | --- | --- |
| `AbnfAlternation` | `ALPHA / DIGIT` | 選択肢の式の一覧 |
| `AbnfConcatenation` | `ALPHA DIGIT` | 連結する式の一覧 |
| `AbnfRepetition` | `1*3DIGIT` | 下限、上限、繰り返す式 |
| `AbnfGroup` | `(ALPHA / DIGIT)` | グループ内の式 |
| `AbnfOption` | `["-"]` | 省略可能な式 |
| `AbnfReference` | `DIGIT` | 参照先の規則名 |
| `AbnfLiteral` | `"abc"`、`%i"abc"`、`%s"AbC"` | 文字列と大小文字を区別するかどうか。区別するのは `%s` の場合 |
| `AbnfNumeric` | `%b10.11`、`%d65`、`%x30-39` | 基数、値の一覧、範囲の終点。範囲の始点は一覧の唯一の要素 |
| `AbnfProse` | `<implementation defined>` | 山括弧内の自由記述 |

反復回数と数値終端には `BigInteger` を使います。`3DIGIT` は下限と上限がともに 3 です。`*4DIGIT` は下限 0、上限 4 です。`2*DIGIT` のように上限を省略した場合は `null` で表します。数値終端のドット区切りは値の列、ハイフン区切りは両端を含む範囲です。

## 構文解析

`AbnfParser` は現在の読み取り位置を持つ再帰下降パーサーです。字句と構文を入力文字列から直接読み取ります。

1. `ReadRules` が規則名と定義演算子を読み、右辺を `ReadAlternation` に渡します。
2. `ReadAlternation` はスラッシュで区切られた連結を読み、`ReadConcatenation` は空白で区切られた反復または要素を読みます。単独の式はそのまま返します。
3. `ReadRepetition` が回数指定を読み、`ReadElement` が対象の要素を読みます。これにより、反復、連結、交替の順に強く結び付きます。
4. 丸括弧や角括弧の内側は `ReadAlternation` で再帰的に解析します。括弧の入れ子の上限は 256 段です。

規則名は行頭の ASCII 英字で始まり、後続文字には ASCII の英数字とハイフンを使えます。空行やセミコロンで始まるコメント行では、行頭にスペースやタブを置けます。規則内では、改行後の行がスペースまたはタブで始まるときに、その改行を継続行の区切りとして扱います。行末コメントに続く改行にも同じ規則を適用します。

`ParserSource` は元の文字列の位置を保持しながら、LF と CRLF をそれぞれ 1 回の改行として扱います。空でない入力の末尾に LF がなければ、解析時に仮想的な LF を補います。空文字列は構文エラーになり、空行やコメント行だけの入力からは空の規則リストが返ります。

## エラー処理

`AbnfParser.Parse` に `null` を渡すと `ArgumentNullException` が発生します。構文エラーでは `AbnfParseException` が発生し、`Line` と `Column` にエラー位置が 1 始まりで入ります。たとえば `a = 3*2DIGIT` では上限が下限より小さいため、1 行 8 列でエラーになります。括弧の閉じ忘れ、基数に合わない数字、逆順の数値範囲も構文エラーです。

| バイト列照合での条件 | 例外 |
| --- | --- |
| コンストラクターの規則一覧、または開始規則名が `null` | `ArgumentNullException` |
| 通常定義が重複、追加定義に先行する通常定義がない、または開始規則が未定義 | `ArgumentException` |
| 照合中に未定義の規則を参照 | `InvalidOperationException` |
| 照合中に自由記述など、対応していない式に到達 | `NotSupportedException` |

## 実装ファイルと検証

- [AbnfParser.cs](ABNF/Parsing/AbnfParser.cs) は入力の走査と構文解析を担当します。
- [ABNF/Expressions/](ABNF/Expressions/) に規則と式の型を 1 ファイルずつ定義します。
- [AbnfParseException.cs](ABNF/Parsing/AbnfParseException.cs) はエラー位置を保持します。
- [AbnfByteParser.cs](ABNF/Matching/AbnfByteParser.cs) は公開 API と規則登録を担当します。照合処理は同じ `MatchSession` の部分クラスに分けています。基本式の照合と状態管理は [MatchSession.cs](ABNF/Matching/AbnfByteParser.MatchSession.cs)、範囲を先に絞る処理は [ExactMatching.cs](ABNF/Matching/AbnfByteParser.ExactMatching.cs)、連結と再帰は [Concatenation.cs](ABNF/Matching/AbnfByteParser.Concatenation.cs)、反復は [Repetition.cs](ABNF/Matching/AbnfByteParser.Repetition.cs) が担当します。
- [ABNF/Compatibility/](ABNF/Compatibility/) に .NET Standard 2.0 向けの互換性コードを置きます。
- [AbnfParserTests.cs](ABNF.Tests/AbnfParserTests.cs) は演算子の優先順位、継続行と追加定義、反復と終端、エラー位置を検証します。
- [AbnfByteParserTests.cs](ABNF.Tests/AbnfByteParserTests.cs) は入力全体の一致、左再帰、反復時の子の順序、数値終端の境界値、不正な規則定義や参照を検証します。
- [Program.cs](ABNFConsole/Program.cs) は文法の構文木を表示し、コマンドライン引数を想定したバイト列の照合も行う使用例です。

リポジトリのルートで .NET 10 SDK を使って実行します。

```sh
dotnet build ABNF/Abnf.csproj
dotnet test ABNF.Tests/Abnf.Tests.csproj
dotnet run --project ABNFConsole/ABNFConsole.csproj
```
