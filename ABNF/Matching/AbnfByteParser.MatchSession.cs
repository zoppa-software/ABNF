using System.Collections;

namespace Abnf;

public sealed partial class AbnfByteParser
{
    /// <summary>1 回の解析に使う規則の照合状態と評価待ちキューを保持します。</summary>
    private sealed partial class MatchSession
    {
        private readonly Dictionary<string, Rule> _rules;
        private readonly ReadOnlyMemory<byte> _source;

        /// <summary>規則名と入力の開始位置ごとに照合状態を保持します。</summary>
        private readonly Dictionary<(string Name, int Offset), RuleState> _states = [];

        /// <summary>初回評価または再評価を待つ照合状態を保持します。</summary>
        private readonly Queue<RuleState> _pending = [];

        /// <summary>規則辞書と入力を受け取り、一度の照合に必要な状態を初期化します。</summary>
        public MatchSession(Dictionary<string, Rule> rules, ReadOnlyMemory<byte> source)
        {
            _rules = rules;
            _source = source;
        }

        /// <summary>開始規則を入力の先頭から評価し、末尾まで到達する候補を探します。</summary>
        /// <param name="rule">開始規則。</param>
        /// <returns>入力全体に一致した結果。一致しない場合は <see langword="null"/>。</returns>
        public AbnfByteMatch? Parse(Rule rule)
        {
            if (TryMatchExactRoot(rule, out var exactMatch))
                return exactMatch;

            var root = GetState(rule, 0);
            while (_pending.Count > 0) {
                var state = _pending.Dequeue();
                state.IsQueued = false;
                Evaluate(state);
                // 同じ開始規則が短い範囲に一致していても、入力末尾まで届く候補を探し続ける。
                if (root.Matches.TryGetValue(_source.Length, out var match))
                    return match;
            }

            return null;
        }

        /// <summary>規則の選択肢を評価し、新しい一致候補が見つかれば参照元を再評価の対象にします。</summary>
        private void Evaluate(RuleState state)
        {
            // 同じ規則・開始位置・終了位置の組み合わせでは、最初に見つかった一致結果を保持する。
            // 新しい終了位置が見つかるたびに参照元を再評価し、左再帰でも既知の一致から先へ進める。
            foreach (var expression in state.Rule.Alternatives) {
                foreach (var (end, children) in MatchRuleAlternative(expression, state)) {
                    if (state.Matches.ContainsKey(end))
                        continue;

                    state.Matches.Add(end, new AbnfByteMatch(_source,
                        state.Rule.Name, state.Offset, end - state.Offset,
                        children is null ? Array.Empty<AbnfByteMatch>() : new MatchChildren(children)));
                    state.MatchEnds.Add(end);

                    // 参照元を再評価する前に、差分照合を再開する位置を記録します。
                    if (state.MatchObservers is { } observers) {
                        foreach (var markChanged in observers.Values)
                            markChanged();
                    }
                    foreach (var dependent in state.Dependents)
                        Schedule(dependent);
                }
            }
        }

        /// <summary>評価待ちの状態が重複しないようにキューへ追加します。</summary>
        private void Schedule(RuleState state)
        {
            if (state.IsQueued)
                return;

            state.IsQueued = true;
            _pending.Enqueue(state);
        }

        /// <summary>参照先に新しい終了位置が追加されたときの通知と、再評価する参照元を登録します。</summary>
        private static void ObserveMatches(RuleState target, RuleState caller, object observer, Action markChanged)
        {
            target.Dependents.Add(caller);
            (target.MatchObservers ??= [])[observer] = markChanged;
        }

        /// <summary>外側の丸括弧を順に外し、内側の式を取得します。</summary>
        private static AbnfExpression UnwrapGroup(AbnfExpression expression)
        {
            while (expression is AbnfGroup group)
                expression = group.Expression;
            return expression;
        }

        /// <summary>規則参照や反復を含まず、終端とその組み合わせだけで照合できる式か調べます。</summary>
        private static bool IsTerminalExpression(AbnfExpression expression) => expression switch
        {
            AbnfLiteral or AbnfNumeric => true,
            AbnfGroup group => IsTerminalExpression(group.Expression),
            AbnfOption option => IsTerminalExpression(option.Expression),
            AbnfAlternation alternation => alternation.Alternatives.All(IsTerminalExpression),
            AbnfConcatenation concatenation => concatenation.Elements.All(IsTerminalExpression),
            _ => false
        };

        /// <summary>大文字と小文字を区別しない照合のために、ASCII の大文字を小文字に変換します。</summary>
        private static char FoldAscii(char value) => value is >= 'A' and <= 'Z' ? (char)(value + 'a' - 'A') : value;

        /// <summary>規則と開始位置に対応する状態を取得し、新規の場合は初回評価を予約します。</summary>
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

        /// <summary>式の種類に応じて照合し、指定位置から到達できる候補を返します。</summary>
        /// <param name="expression">照合する式。</param>
        /// <param name="offset">照合を始めるバイト位置。</param>
        /// <param name="caller">規則参照の依存先を記録する際に使う、現在評価中の状態。</param>
        /// <param name="observeReference">反復の要素が参照した規則の状態を通知します。</param>
        /// <returns>一致候補の終了位置と子規則の結果。</returns>
        private IEnumerable<Path> Match(
            AbnfExpression expression, int offset, RuleState caller, Action<RuleState>? observeReference = null)
        {
            switch (expression) {
                case AbnfAlternation alternation:
                    return alternation.Alternatives.SelectMany(part => Match(part, offset, caller, observeReference));
                case AbnfConcatenation concatenation:
                    return MatchConcatenation(concatenation.Elements, offset, caller, observeReference);
                case AbnfRepetition repetition:
                    return MatchRepetition(repetition, offset, caller);
                case AbnfGroup group:
                    return Match(group.Expression, offset, caller, observeReference);
                case AbnfOption option:
                    return Match(option.Expression, offset, caller, observeReference).Prepend(new Path(offset, null));
                case AbnfReference reference:
                    if (!_rules.TryGetValue(reference.Name, out var rule))
                        throw new InvalidOperationException(ExceptionMessages.Format("UndefinedReferencedRule", reference.Name));

                    var target = GetState(rule, offset);
                    target.Dependents.Add(caller);
                    observeReference?.Invoke(target);
                    // 自己参照では、列挙を始める前に確定した件数までを追加順に読み取ります。
                    return ReferenceEquals(target, caller)
                        ? ReadMatches(target, target.MatchEnds.Count)
                        : target.Matches.Select(match => new Path(match.Key, new ChildSequence(match.Value)));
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

        /// <summary>評価開始時に確定していた一致候補を追加順に返します。</summary>
        private static IEnumerable<Path> ReadMatches(RuleState state, int count, int start = 0)
        {
            for (var index = start; index < count; index++) {
                var end = state.MatchEnds[index];
                yield return new Path(end, new ChildSequence(state.Matches[end]));
            }
        }

        /// <summary>リテラルを入力バイトと 1 文字ずつ比較し、一致時は終了位置を返します。</summary>
        private Path[] MatchLiteral(AbnfLiteral literal, int offset) =>
            MatchesLiteral(literal, offset) ? [new Path(offset + literal.Value.Length, null)] : [];

        /// <summary>指定位置からリテラルを比較し、設定に応じて ASCII の大小文字を区別します。</summary>
        private bool MatchesLiteral(AbnfLiteral literal, int offset)
        {
            var bytes = _source.Span.Slice(offset);
            if (literal.Value.Length > bytes.Length)
                return false;

            for (var i = 0; i < literal.Value.Length; i++) {
                var actual = (char)bytes[i];
                var expected = literal.Value[i];
                if (!literal.IsCaseSensitive) {
                    actual = FoldAscii(actual);
                    expected = FoldAscii(expected);
                }

                if (actual != expected)
                    return false;
            }

            return true;
        }

        /// <summary>数値式の範囲または値の列を入力バイトと比較します。</summary>
        private Path[] MatchNumeric(AbnfNumeric numeric, int offset)
        {
            var bytes = _source.Span.Slice(offset);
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

        // 1 つの規則を特定のバイト位置から照合したときの状態。
        private sealed class RuleState(Rule rule, int offset)
        {
            public Rule Rule { get; } = rule;
            public int Offset { get; } = offset;
            // キーは入力先頭から数えた、一致範囲の直後のバイト位置。
            public Dictionary<int, AbnfByteMatch> Matches { get; } = [];
            // 自己参照が一致候補を追加順に読み取るための終了位置の一覧。
            public List<int> MatchEnds { get; } = [];
            // 選択肢ごとに、延長済みの候補数を記録します。
            public Dictionary<AbnfConcatenation, int>? LeftRecursionCursors { get; set; }
            public Dictionary<AbnfExpression, int>? ReferenceCursors { get; set; }
            // 右再帰する選択肢ごとに、参照先と処理済みの候補数を記録します。
            public Dictionary<AbnfConcatenation, (RuleState Target, int MatchCount)>? RightRecursionCursors { get; set; }
            // 後続規則ごとに、各先頭候補の結合済み件数を保持します。
            public Dictionary<Rule, LeftRecursiveSuffixes>? LeftRecursiveSuffixes { get; set; }
            // 規則参照を反復したときの探索結果を、参照先と開始位置ごとに保持します。
            public Dictionary<(RepeatedExpression Repeated, int Offset, AbnfExpression? Alternative), ReferencedRepetition>? ReferencedRepetitions { get; set; }
            // この状態の候補が増えたときに再評価する参照元の状態。
            public HashSet<RuleState> Dependents { get; } = [];
            // 一致が増えた位置を、差分を処理する参照元へ通知します。
            public Dictionary<object, Action>? MatchObservers { get; set; }
            // この状態が評価待ちキューに登録済みかどうか。
            public bool IsQueued { get; set; }
        }

        // 子規則の一致結果を 1 件、または連結した 2 つの列として保持する。反復では既存の列を共有する。
        private sealed class ChildSequence
        {
            private readonly AbnfByteMatch? _match;
            private readonly ChildSequence? _left;
            private readonly ChildSequence? _right;

            /// <summary>単一の子規則の結果を持つ列を作ります。</summary>
            public ChildSequence(AbnfByteMatch match)
            {
                _match = match;
                Count = 1;
            }

            /// <summary>二つの列を、要素をコピーせずに一つの列として保持します。</summary>
            private ChildSequence(ChildSequence left, ChildSequence right)
            {
                _left = left;
                _right = right;
                Count = left.Count + right.Count;
            }

            public int Count { get; }

            /// <summary>空の列を省き、既存の子の列を共有したまま照合順に連結します。</summary>
            public static ChildSequence? Concat(ChildSequence? left, ChildSequence? right) =>
                left is null ? right : right is null ? left : new ChildSequence(left, right);

            /// <summary>共有している子の列を、照合順に並んだ配列に展開します。</summary>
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

        /// <summary>子規則の一致結果を読み取り専用リストとして公開します。</summary>
        private sealed class MatchChildren(ChildSequence children) : IReadOnlyList<AbnfByteMatch>
        {
            // インデックスでの取得や列挙が最初に行われたときに配列を作り、以降のアクセスで共有する。
            private readonly Lazy<AbnfByteMatch[]> _items = new(children.ToArray);

            public int Count { get; } = children.Count;
            public AbnfByteMatch this[int index] =>
                (uint)index < (uint)Count ? _items.Value[index] : throw new ArgumentOutOfRangeException(nameof(index));

            /// <summary>初回の列挙で子の配列を作り、照合順に列挙します。</summary>
            public IEnumerator<AbnfByteMatch> GetEnumerator() =>
                ((IEnumerable<AbnfByteMatch>)_items.Value).GetEnumerator();

            /// <summary>非ジェネリックの列挙にも、同じ順序の列挙子を返します。</summary>
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        /// <summary>式の照合で見つかった一致候補を表します。</summary>
        /// <param name="End">一致範囲の直後のバイト位置。</param>
        /// <param name="Children">照合順に並んだ子規則の一致結果。子がない場合は <see langword="null"/>。</param>
        private readonly record struct Path(int End, ChildSequence? Children);
    }
}
