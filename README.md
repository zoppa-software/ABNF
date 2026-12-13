# ABNF

ABNF（Augmented Backus–Naur Form）で記述した文法を読み取り、その規則に従ってバイト列やコマンドライン引数を照合する C# ライブラリです。ライブラリは .NET Standard 2.0 を対象としています。

## 使い方

利用するプロジェクトから [ABNF/Abnf.csproj](ABNF/Abnf.csproj) を参照します。

### バイト列を照合する

```csharp
using System.Text;
using Abnf;

var rules = AbnfParser.Parse("number = 1*DIGIT");
var parser = new AbnfByteParser(rules);
var match = parser.Parse("number", Encoding.ASCII.GetBytes("123"));

Console.WriteLine(match?.Length); // 3
```

`AbnfParser.Parse` は ABNF 文法を規則の一覧に変換します。文法に構文エラーがある場合は、行番号と列番号を持つ `AbnfParseException` を投げます。

`AbnfByteParser.Parse` は指定した開始規則で入力全体を照合します。一致した場合はバイト単位の開始位置と長さ、子規則の一致結果を含む `AbnfByteMatch` を返し、一致しない場合は `null` を返します。

### コマンドライン引数を照合する

```csharp
using Abnf;

const string grammar = """
    command = %s"--port" %x00 1*DIGIT
    """;

var match = AbnfCommandParser.Parse(grammar, "command", new[] { "--port", "8080" });
Console.WriteLine(match?.Length); // 11
```

`AbnfCommandParser` は引数を NUL 文字で連結し、UTF-8 のバイト列として照合します。

### 一致結果とエラーを扱う

`AbnfByteMatch.Offset` は入力先頭からの 0 始まりのバイト位置、`Length` は一致したバイト数です。`Source.Slice(match.Offset, match.Length)` でその規則が一致した範囲を取り出せます。`Children` には、照合で直接参照した子規則の結果が順に入ります。`ToTreeString()` は規則名と一致範囲をツリー形式で表示します。

文法エラーは `AbnfParseException` の `Line` と `Column` で確認できます。どちらも 1 始まりです。文法が正しく、入力全体に一致する経路がない場合は `null` が返ります。

同じ文法で繰り返し照合する場合は、作成した `AbnfByteParser` を再利用できます。文法で定義していない `DIGIT`、`ALPHA`、`OCTET` などの基本規則は、組み込みの定義で補われます。

## ビルドとテスト

.NET 10 SDK を用意し、リポジトリのルートで実行します。

```sh
dotnet build ABNF/Abnf.csproj
dotnet test ABNF.Tests/Abnf.Tests.csproj
dotnet run --project ABNFConsole/ABNFConsole.csproj
```

実装の詳細は [設計ドキュメント](design_doc.md) または [図解版](design_doc.html) を参照してください。

## ライセンス

このプロジェクトは [Apache License 2.0](LICENSE) の下で配布されています。
