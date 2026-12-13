# Repository Guidelines

## プロジェクト構成

- `ABNF/` は C# の ABNF パーサーライブラリです。`ABNF/Parsing/` に文法の構文解析とエラー位置を扱う型、`ABNF/Matching/` にバイト列の照合と一致結果を扱う型を置きます。`ABNF/Expressions/` には規則と式の型を 1 ファイルずつ定義します。`ABNF/Compatibility/` には .NET Standard 2.0 向けの互換性コードを置きます。
- `ABNF.Tests/` には xUnit のテストがあります。文法の入力例は `AbnfParserTests.cs` に記述されています。
- `ABNFConsole/` はパーサーの使用例です。`Program.cs` に記述された文法を解析し、結果を標準出力に表示します。

## ビルド・実行

.NET 10 SDK を使い、リポジトリのルートから実行します。

- `dotnet build ABNF/Abnf.csproj` でライブラリをビルドします。
- `dotnet test ABNF.Tests/Abnf.Tests.csproj` で xUnit の全テストを実行します。
- `dotnet run --project ABNFConsole/ABNFConsole.csproj` でコンソールの使用例を実行します。

## コーディング規約

C# はスペース4つでインデントし、既存コードに合わせてファイルスコープの名前空間を使います。型とメソッドは `PascalCase`、引数とローカル変数は `camelCase`、プライベートのインスタンスフィールドは `_camelCase` とします。公開 API の XML ドキュメントを更新する際は、既存の日本語表記に合わせます。

## テスト

テスト名には `ParsesOperatorPrecedence` のように確認する動作を記述します。単一ケースには `[Fact]`、複数の入力を検証する場合は `[Theory]` と `[InlineData]` を使います。構文解析を変更した場合は、該当する入力例で式の型や値を検証します。エラー報告を変更した場合は、例外の行と列も確認します。

## コミットとプルリクエスト

コミットの件名は変更内容が分かる短い文にします。プルリクエストには変更の目的、影響する構文や API、実行したテストと結果を記載します。関連 Issue がある場合はリンクし、解析結果やエラー表示が変わる場合は入力例と期待する結果を添えます。
