using System.Globalization;
using System.Resources;

namespace Abnf;

/// <summary>
/// ライブラリの例外メッセージをリソースから取得します。
/// </summary>
internal static class ExceptionMessages
{
    /// <summary>
    /// 例外メッセージのリソースを管理します。
    /// </summary>
    private static readonly ResourceManager Resources = new("Abnf.Resources.ExceptionMessages", typeof(ExceptionMessages).Assembly);

    /// <summary>
    /// リソースから取得したメッセージ書式に、現在のカルチャで引数を埋め込みます。
    /// </summary>
    /// <param name="name">メッセージ書式のリソースキー。</param>
    /// <param name="arguments">メッセージ書式に埋め込む値。</param>
    /// <returns>書式化したメッセージ。</returns>
    internal static string Format(string name, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Get(name), arguments);

    /// <summary>
    /// 現在の UI カルチャに対応するメッセージを取得します。
    /// </summary>
    /// <param name="name">メッセージのリソースキー。</param>
    /// <returns>指定したキーに対応するメッセージ。</returns>
    internal static string Get(string name) => Resources.GetString(name)!;
}
