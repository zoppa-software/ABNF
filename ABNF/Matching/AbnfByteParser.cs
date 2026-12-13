using System.Collections;

namespace Abnf;

/// <summary>解析済みの ABNF 規則を使ってバイト列を解析します。</summary>
public sealed class AbnfByteParser
{
    private static readonly IReadOnlyList<AbnfRule> CoreRules = AbnfParser.Parse("""
        ALPHA = %x41-5A / %x61-7A
        BIT = "0" / "1"
        CHAR = %x01-7F
        CR = %x0D
        CRLF = CR LF
        CTL = %x00-1F / %x7F
        DIGIT = %x30-39
        DQUOTE = %x22
        HEXDIG = DIGIT / "A" / "B" / "C" / "D" / "E" / "F"
        HTAB = %x09
        LF = %x0A
        LWSP = *(WSP / CRLF WSP)
        OCTET = %x00-FF
        SP = %x20
        VCHAR = %x21-7E
        WSP = SP / HTAB
        """);

    private readonly Dictionary<string, Rule> _rules = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>規則リストからバイト列パーサーを初期化します。</summary>
    /// <param name="rules">定義順に並んだ ABNF 規則。定義されていない基本規則は組み込みの定義で補います。</param>
    /// <exception cref="ArgumentNullException"><paramref name="rules"/> が <see langword="null"/> の場合。</exception>
    /// <exception cref="ArgumentException">通常定義が重複するか、追加定義に先行する通常定義がない場合。</exception>
    public AbnfByteParser(IEnumerable<AbnfRule> rules)
    {
        if (rules is null)
            throw new ArgumentNullException(nameof(rules));

        foreach (var rule in rules) {
            if (rule.IsIncremental) {
                if (!_rules.TryGetValue(rule.Name, out var definition))
                    throw new ArgumentException(ExceptionMessages.Format("MissingBaseRule", rule.Name), nameof(rules));

                definition.Alternatives.Add(rule.Expression);
            }
            else {
                if (_rules.ContainsKey(rule.Name))
                    throw new ArgumentException(ExceptionMessages.Format("DuplicateBaseRule", rule.Name), nameof(rules));

                _rules.Add(rule.Name, new Rule(rule.Name, [rule.Expression]));
            }
        }

        foreach (var rule in CoreRules) {
            if (!_rules.ContainsKey(rule.Name))
                _rules.Add(rule.Name, new Rule(rule.Name, [rule.Expression]));
        }
    }

    /// <summary>指定した規則で入力全体を解析します。</summary>
    /// <param name="ruleName">解析を開始する規則名。ASCII の大小文字を区別しません。</param>
    /// <param name="source">解析するバイト列。</param>
    /// <returns>開始規則を根とする一致結果。入力全体に一致する経路が複数ある場合はそのうちの 1 件、不一致の場合は <see langword="null"/>。</returns>
    /// <exception cref="ArgumentNullException"><paramref name="ruleName"/> が <see langword="null"/> の場合。</exception>
    /// <exception cref="ArgumentException">開始規則が定義されていない場合。</exception>
    /// <exception cref="InvalidOperationException">解析中に未定義の規則を参照した場合。</exception>
    /// <exception cref="NotSupportedException">解析中に自由記述など、バイト列との照合に対応していない式に到達した場合。</exception>
    public AbnfByteMatch? Parse(string ruleName, ReadOnlyMemory<byte> source)
    {
        if (ruleName is null)
            throw new ArgumentNullException(nameof(ruleName));
        if (!_rules.TryGetValue(ruleName, out var rule))
            throw new ArgumentException(ExceptionMessages.Format("UndefinedStartRule", ruleName), nameof(ruleName));

        return new MatchSession(_rules, source).Parse(rule);
    }

    // 1 回の Parse 呼び出しにおける一致候補と、評価待ちの状態を管理する。
    private sealed class MatchSession(Dictionary<string, Rule> rules, ReadOnlyMemory<byte> source)
    {
        private readonly Dictionary<(string Name, int Offset), RuleState> _states = [];
        private readonly Queue<RuleState> _pending = [];

        public AbnfByteMatch? Parse(Rule rule)
        {
            var root = GetState(rule, 0);
            while (_pending.Count > 0) {
                var state = _pending.Dequeue();
                state.IsQueued = false;
                Evaluate(state);
                // 同じ開始規則が短い範囲に一致していても、入力末尾まで届く候補を探し続ける。
                if (root.Matches.TryGetValue(source.Length, out var match))
                    return match;
            }

            return null;
        }

        private void Evaluate(RuleState state)
        {
            // 同じ規則・開始位置・終了位置の組み合わせでは、最初に見つかった一致結果を保持する。
            // 新しい終了位置が見つかるたびに参照元を再評価し、左再帰でも既知の一致から先へ進める。
            foreach (var expression in state.Rule.Alternatives) {
                foreach (var (end, children) in Match(expression, state.Offset, state)) {
                    if (state.Matches.ContainsKey(end))
                        continue;

                    state.Matches.Add(end, new AbnfByteMatch(source,
                        state.Rule.Name, state.Offset, end - state.Offset,
                        children is null ? Array.Empty<AbnfByteMatch>() : new MatchChildren(children)));

                    foreach (var dependent in state.Dependents)
                        Schedule(dependent);
                }
            }
        }

        private static char FoldAscii(char value) => value is >= 'A' and <= 'Z' ? (char)(value + 'a' - 'A') : value;

        private RuleState GetState(Rule rule, int offset)
        {
            var key = (rule.Name, offset);
            if (_states.TryGetValue(key, out var state))
                return state;

            state = new RuleState(rule, offset);
            _states.Add(key, state);
            Schedule(state);
            return state;
        }

        private IEnumerable<Path> Match(AbnfExpression expression, int offset, RuleState caller)
        {
            switch (expression) {
                case AbnfAlternation alternation:
                    return alternation.Alternatives.SelectMany(part => Match(part, offset, caller));
                case AbnfConcatenation concatenation:
                    return MatchConcatenation(concatenation.Elements, offset, caller);
                case AbnfRepetition repetition:
                    return MatchRepetition(repetition, offset, caller);
                case AbnfGroup group:
                    return Match(group.Expression, offset, caller);
                case AbnfOption option:
                    return Match(option.Expression, offset, caller).Prepend(new Path(offset, null));
                case AbnfReference reference:
                    if (!rules.TryGetValue(reference.Name, out var rule))
                        throw new InvalidOperationException(ExceptionMessages.Format("UndefinedReferencedRule", reference.Name));

                    var target = GetState(rule, offset);
                    target.Dependents.Add(caller);
                    var paths = target.Matches.Select(match => new Path(match.Key, new ChildSequence(match.Value)));
                    // 参照先が評価中の規則と同じ開始位置なら、列挙中に一致結果が増える可能性があるため配列に退避する。
                    return ReferenceEquals(target, caller) ? paths.ToArray() : paths;
                case AbnfLiteral literal:
                    return MatchLiteral(literal, offset);
                case AbnfNumeric numeric:
                    return MatchNumeric(numeric, offset);
                case AbnfProse:
                    throw new NotSupportedException(ExceptionMessages.Get("UnsupportedProse"));
                default:
                    throw new NotSupportedException(ExceptionMessages.Format("UnsupportedExpression", expression.GetType().Name));
            }
        }

        private IEnumerable<Path> MatchConcatenation(
            IReadOnlyList<AbnfExpression> elements, int offset, RuleState caller)
        {
            List<Path> paths = [new Path(offset, null)];
            List<Path> nextPaths = [];
            var seenEnds = new HashSet<int>();
            // 同じ位置で終わる経路は次の要素を同じ位置から照合するため、最初の経路を残す。
            foreach (var element in elements) {
                nextPaths.Clear();
                seenEnds.Clear();
                foreach (var path in paths) {
                    foreach (var next in Match(element, path.End, caller)) {
                        if (seenEnds.Add(next.End))
                            nextPaths.Add(new Path(next.End, ChildSequence.Concat(path.Children, next.Children)));
                    }
                }

                // 今回の候補を次の要素に渡し、使い終わったリストを次の記録先にする。
                (paths, nextPaths) = (nextPaths, paths);
                if (paths.Count == 0)
                    break;
            }

            return paths;
        }

        private Path[] MatchLiteral(AbnfLiteral literal, int offset)
        {
            var bytes = source.Span.Slice(offset);
            if (literal.Value.Length > bytes.Length)
                return [];

            for (var i = 0; i < literal.Value.Length; i++) {
                var actual = (char)bytes[i];
                var expected = literal.Value[i];
                if (!literal.IsCaseSensitive) {
                    actual = FoldAscii(actual);
                    expected = FoldAscii(expected);
                }

                if (actual != expected)
                    return [];
            }

            return [new Path(offset + literal.Value.Length, null)];
        }

        private Path[] MatchNumeric(AbnfNumeric numeric, int offset)
        {
            var bytes = source.Span.Slice(offset);
            if (numeric.RangeEnd is { } end) {
                // 範囲は入力の 1 バイトと比較する。上限が 255 を超えても、範囲内のバイトには一致する。
                return bytes.Length > 0 && numeric.Values[0].CompareTo((long)bytes[0]) <= 0
                    && end.CompareTo((long)bytes[0]) >= 0
                    ? [new Path(offset + 1, null)]
                    : [];
            }

            if (numeric.Values is AbnfNumeric.ParsedValues parsed) {
                var expected = parsed.Bytes;
                return expected is not null && bytes.StartsWith(expected.AsSpan())
                    ? [new Path(offset + expected.Length, null)]
                    : [];
            }

            // 呼び出し元から渡された値の列は、照合時点の内容を読み取る。
            if (numeric.Values.Count > bytes.Length)
                return [];

            for (var i = 0; i < numeric.Values.Count; i++) {
                if (numeric.Values[i].CompareTo((long)bytes[i]) != 0)
                    return [];
            }

            return [new Path(offset + numeric.Values.Count, null)];
        }

        private IEnumerable<Path> MatchRepetition(AbnfRepetition repetition, int offset, RuleState caller)
        {
            var paths = new[] { (Path: new Path(offset, null), CanPad: false) };
            // count は入力位置が進んだ反復だけを数える。空一致で下限を補えるかは経路ごとに記録する。
            for (var count = 0; paths.Length > 0; count++) {
                var nextPaths = new Dictionary<(int End, bool CanPad), Path>();
                foreach (var (path, canPad) in paths) {
                    var canConsume = repetition.Maximum is null || count < repetition.Maximum;
                    var matches = canConsume ? Match(repetition.Element, path.End, caller).ToArray() : [];
                    // 経路の途中に空一致があれば、反復の下限に足りない回数を補える。
                    var allowsPadding = canPad || matches.Any(next => next.End == path.End);
                    if (count >= repetition.Minimum || allowsPadding)
                        yield return path;

                    // 入力が進む経路を次の反復へ渡し、上限なしの反復でも同じ位置で回り続けるのを防ぐ。
                    foreach (var next in matches) {
                        // 終了位置が同じでも、空一致で下限を補える経路は区別する。
                        var key = (next.End, allowsPadding);
                        if (next.End > path.End && !nextPaths.ContainsKey(key)) {
                            nextPaths.Add(key,
                                new Path(next.End, ChildSequence.Concat(path.Children, next.Children)));
                        }
                    }
                }

                paths = nextPaths.Select(next => (next.Value, next.Key.CanPad)).ToArray();
            }
        }

        private void Schedule(RuleState state)
        {
            if (state.IsQueued)
                return;

            state.IsQueued = true;
            _pending.Enqueue(state);
        }

        // 子規則の一致結果を 1 件、または連結した 2 つの列として保持する。反復では既存の列を共有する。
        private sealed class ChildSequence
        {
            private readonly AbnfByteMatch? _match;
            private readonly ChildSequence? _left;
            private readonly ChildSequence? _right;

            public ChildSequence(AbnfByteMatch match)
            {
                _match = match;
                Count = 1;
            }

            private ChildSequence(ChildSequence left, ChildSequence right)
            {
                _left = left;
                _right = right;
                Count = left.Count + right.Count;
            }

            public int Count { get; }

            public static ChildSequence? Concat(ChildSequence? left, ChildSequence? right) =>
                left is null ? right : right is null ? left : new ChildSequence(left, right);

            public AbnfByteMatch[] ToArray()
            {
                var result = new AbnfByteMatch[Count];
                var index = result.Length;
                var pending = new Stack<ChildSequence>();
                pending.Push(this);

                // 反復では前半に既存の列、後半に今回の子が入る。後半から配列の末尾を埋めると、処理待ちの後半がスタックにたまりにくい。
                while (pending.Count > 0) {
                    var sequence = pending.Pop();
                    if (sequence._match is { } match) {
                        result[--index] = match;
                    }
                    else {
                        pending.Push(sequence._left!);
                        pending.Push(sequence._right!);
                    }
                }

                return result;
            }
        }

        private sealed class MatchChildren(ChildSequence children) : IReadOnlyList<AbnfByteMatch>
        {
            // インデックスでの取得や列挙が最初に行われたときに配列を作り、以降のアクセスで共有する。
            private readonly Lazy<AbnfByteMatch[]> _items = new(children.ToArray);

            public int Count { get; } = children.Count;
            public AbnfByteMatch this[int index] =>
                (uint)index < (uint)Count ? _items.Value[index] : throw new ArgumentOutOfRangeException(nameof(index));

            public IEnumerator<AbnfByteMatch> GetEnumerator() =>
                ((IEnumerable<AbnfByteMatch>)_items.Value).GetEnumerator();

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        private readonly record struct Path(int End, ChildSequence? Children);

        // 1 つの規則を特定のバイト位置から照合したときの状態。
        private sealed class RuleState(Rule rule, int offset)
        {
            public Rule Rule { get; } = rule;
            public int Offset { get; } = offset;
            // キーは入力先頭から数えた、一致範囲の直後のバイト位置。
            public Dictionary<int, AbnfByteMatch> Matches { get; } = [];
            // この状態の候補が増えたときに再評価する参照元の状態。
            public HashSet<RuleState> Dependents { get; } = [];
            public bool IsQueued { get; set; }
        }
    }

    private sealed record Rule(string Name, List<AbnfExpression> Alternatives);
}
