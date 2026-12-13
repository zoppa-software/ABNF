namespace Abnf;

public sealed partial class AbnfByteParser
{
    private sealed partial class MatchSession
    {
        /// <summary>指定された反復回数の範囲を満たす一致候補を返します。</summary>
        private IEnumerable<Path> MatchRepetition(AbnfRepetition repetition, int offset, RuleState caller)
        {
            if (GetIncrementalRepetition(repetition, caller) is { } rule)
                return MatchUnboundedReferenceRepetition(rule, offset, caller, alternative: null);

            var stable = HasStableMatchesDuringEvaluation(repetition.Element, caller.Rule);
            if (stable && repetition.Minimum.IsZero && repetition.Maximum is null)
                return MatchUnboundedRepetition(repetition.Element, offset, caller);

            return MatchBoundedOrDependentRepetition(repetition, offset, caller, stable);
        }

        /// <summary>無制限の反復について、参照先の更新を追跡して既存の経路を再利用できる形か調べます。</summary>
        private RepeatedExpression? GetIncrementalRepetition(AbnfRepetition repetition, RuleState caller)
        {
            if (repetition.Maximum is not null)
                return null;

            var element = UnwrapGroup(repetition.Element);
            if (element is AbnfReference reference && GetRepeatedRule(reference, caller) is { } rule) {
                if (repetition.Minimum.IsZero)
                    return new RepeatedExpression(rule, []);

                // 固定幅で必ず進む規則は、候補の順序と反復回数が一致します。
                if (repetition.Minimum.Sign > 0 && repetition.Minimum <= int.MaxValue
                    && rule.Alternatives.Count == 1 && GetFixedTerminal(rule.Alternatives[0]) is { Width: > 0 })
                    return new RepeatedExpression(rule, [], FirstResultIndex: (int)repetition.Minimum);

                // 幅が異なっても空一致がなければ、1 回以上の反復では開始位置の候補だけを除外できます。
                if (repetition.Minimum.IsOne && rule.Alternatives.All(ConsumesInputOnEveryTerminalAlternative))
                    return new RepeatedExpression(rule, [], FirstResultIndex: 1);

                return null;
            }

            if (!repetition.Minimum.IsZero)
                return null;

            if (element is AbnfConcatenation { Elements.Count: > 0 } concatenation
                && UnwrapGroup(concatenation.Elements[0]) is AbnfReference leadingReference
                && GetRepeatedRule(leadingReference, caller) is { } leadingRule
                && concatenation.Elements.Skip(1).All(IsTerminalExpression)) {
                return new RepeatedExpression(leadingRule, concatenation.Elements);
            }

            return CountTrackableReferences(element, caller) > 0 ? new RepeatedExpression(null, [], element) : null;
        }

        /// <summary>すべての終端の選択肢が、成功時に少なくとも 1 バイト消費するか確認します。</summary>
        private static bool ConsumesInputOnEveryTerminalAlternative(AbnfExpression expression) =>
            UnwrapGroup(expression) is AbnfAlternation alternation
                ? alternation.Alternatives.All(ConsumesInputOnEveryTerminalAlternative)
                : GetFixedTerminal(expression) is { Width: > 0 };

        /// <summary>反復式の中で、更新通知を登録できる規則参照を数えます。</summary>
        /// <returns>追跡できる参照の数です。評価中の規則への参照など、差分照合に対応しない式を含む場合は -1 です。</returns>
        private int CountTrackableReferences(AbnfExpression expression, RuleState caller)
        {
            expression = UnwrapGroup(expression);
            if (expression is AbnfReference reference)
                return GetRepeatedRule(reference, caller) is null ? -1 : 1;
            if (expression is AbnfLiteral or AbnfNumeric)
                return 0;
            if (expression is AbnfOption option)
                return CountTrackableReferences(option.Expression, caller);

            var elements = expression switch
            {
                AbnfAlternation alternation => alternation.Alternatives,
                AbnfConcatenation concatenation => concatenation.Elements,
                _ => null
            };
            if (elements is null)
                return -1;

            var count = 0;
            foreach (var part in elements) {
                var references = CountTrackableReferences(part, caller);
                if (references < 0)
                    return -1;
                count += references;
            }
            return count;
        }

        /// <summary>反復中に参照でき、現在評価中の規則とは異なる規則を取得します。</summary>
        private Rule? GetRepeatedRule(AbnfReference reference, RuleState caller) =>
            _rules.TryGetValue(reference.Name, out var rule) && !ReferenceEquals(rule, caller.Rule) ? rule : null;

        /// <summary>追跡済みの反復経路を更新し、呼び出し側に必要な一致候補を返します。</summary>
        private IEnumerable<Path> MatchUnboundedReferenceRepetition(
            RepeatedExpression repeated, int offset, RuleState caller, AbnfExpression? alternative) =>
            ExpandReferencedRepetition(repeated, caller, GetReferencedRepetition(repeated, offset, caller, alternative),
                includeKnown: alternative is null);

        /// <summary>反復式、開始位置、選択肢ごとに探索状態を取得し、初回は作成します。</summary>
        private static ReferencedRepetition GetReferencedRepetition(
            RepeatedExpression repeated, int offset, RuleState caller, AbnfExpression? alternative)
        {
            var repetitions = caller.ReferencedRepetitions ??= [];
            var key = (repeated, offset, alternative);
            if (!repetitions.TryGetValue(key, out var repetition)) {
                repetition = new ReferencedRepetition(offset);
                repetitions.Add(key, repetition);
            }

            return repetition;
        }

        /// <summary>参照先が変化した最初の位置から幅優先探索をやり直します。</summary>
        private IEnumerable<Path> ExpandReferencedRepetition(
            RepeatedExpression repeated, RuleState caller, ReferencedRepetition repetition, bool includeKnown)
        {
            var steps = repetition.Steps;
            var firstChanged = repetition.FirstChanged;
            // 連結の後続式が新たに一致する場合は、確定済みの反復経路も必要です。
            if (includeKnown) {
                for (var index = repeated.FirstResultIndex; index < firstChanged; index++)
                    yield return steps[index].Path;
            }

            RewindReferencedRepetition(repetition);
            for (var index = firstChanged; index < steps.Count; index++) {
                ExpandRepetitionStep(repeated, caller, repetition, index);
                if (index >= repeated.FirstResultIndex)
                    yield return steps[index].Path;
            }
            repetition.FirstChanged = steps.Count;
        }

        /// <summary>既存の反復を変更位置から展開し直し、候補列をその場で更新します。</summary>
        private void AdvanceReferencedRepetition(
            RepeatedExpression repeated, RuleState caller, ReferencedRepetition repetition)
        {
            RewindReferencedRepetition(repetition);
            for (var index = repetition.FirstChanged; index < repetition.Steps.Count; index++)
                ExpandRepetitionStep(repeated, caller, repetition, index);
            repetition.FirstChanged = repetition.Steps.Count;
        }

        /// <summary>変更前の展開で確定していた候補を残し、それより後に発見した経路を取り除きます。</summary>
        private static void RewindReferencedRepetition(ReferencedRepetition repetition)
        {
            var steps = repetition.Steps;
            var firstChanged = repetition.FirstChanged;
            if (firstChanged == steps.Count)
                return;

            // 変更位置より前の展開から発見された候補には、まだ展開していないものも含まれます。
            var discoveredCount = firstChanged == 0 ? 1 : steps[firstChanged - 1].DiscoveredCount;
            // 最初の変化より後に発見した経路を捨て、候補の優先順を保ちます。
            for (var index = discoveredCount; index < steps.Count; index++)
                repetition.Seen.Remove(steps[index].Path.End);
            steps.RemoveRange(discoveredCount, steps.Count - discoveredCount);
        }

        /// <summary>到達済みの一つの位置から反復を一回進め、新しい終了候補と参照先の通知を記録します。</summary>
        private void ExpandRepetitionStep(RepeatedExpression repeated, RuleState caller, ReferencedRepetition repetition, int index)
        {
            var steps = repetition.Steps;
            var step = steps[index];
            var path = step.Path;
            var target = step.Target;
            IEnumerable<Path> candidates;
            if (repeated.Rule is { } rule) {
                if (target is null) {
                    target = GetState(rule, path.End);
                    var offset = path.End;
                    ObserveMatches(target, caller, repetition, () => MarkRepetitionStepChanged(repetition, index, offset));
                }

                candidates = ReadMatches(target, target.MatchEnds.Count);
                if (repeated.Elements is { Count: > 1 } elements)
                    candidates = MatchConcatenation(elements, candidates, caller, firstElement: 1);
            }
            else {
                var offset = path.End;
                // 同じ規則の状態を複数の反復位置から参照できるため、開始位置ごとに通知を登録します。
                object observer = (repetition, offset);
                Action markChanged = () => MarkRepetitionStepChanged(repetition, index, offset);
                Action<RuleState> observe = state => (state.MatchObservers ??= [])[observer] = markChanged;
                candidates = Match(repeated.Expression!, offset, caller, observe);
            }

            foreach (var next in candidates) {
                if (repetition.Seen.Add(next.End)) {
                    var children = ChildSequence.Concat(path.Children, next.Children);
                    steps.Add(new RepetitionStep(new Path(next.End, children)));
                }
            }

            steps[index] = new RepetitionStep(path, target, steps.Count);
        }

        /// <summary>現在も有効な探索位置の通知を受け、再開が必要な最初の位置を更新します。</summary>
        private static void MarkRepetitionStepChanged(ReferencedRepetition repetition, int index, int offset)
        {
            var steps = repetition.Steps;
            // 探索をやり直した結果、この位置に到達できなくなった場合は無視します。
            if (index < steps.Count && steps[index].Path.End == offset)
                repetition.FirstChanged = Math.Min(repetition.FirstChanged, index);
        }

        /// <summary>現在の規則を評価している間に、式の一致候補が変わる可能性がないかを判定します。</summary>
        private bool HasStableMatchesDuringEvaluation(AbnfExpression expression, Rule caller) => expression switch
        {
            AbnfLiteral or AbnfNumeric => true,
            AbnfReference reference => !_rules.TryGetValue(reference.Name, out var rule) || !ReferenceEquals(rule, caller),
            AbnfGroup group => HasStableMatchesDuringEvaluation(group.Expression, caller),
            AbnfOption option => HasStableMatchesDuringEvaluation(option.Expression, caller),
            AbnfAlternation alternation => alternation.Alternatives.All(part => HasStableMatchesDuringEvaluation(part, caller)),
            AbnfConcatenation concatenation => concatenation.Elements.All(part => HasStableMatchesDuringEvaluation(part, caller)),
            _ => false
        };

        /// <summary>反復回数に制約がない式を、同じ入力位置から再評価せずに照合します。</summary>
        private IEnumerable<Path> MatchUnboundedRepetition(
            AbnfExpression element, int offset, RuleState caller)
        {
            // 少ない反復回数の候補から順に調べ、終了位置ごとに最初の経路を保持します。
            var seen = new HashSet<int> { offset };
            var pending = new Queue<Path>();
            pending.Enqueue(new Path(offset, null));
            while (pending.Count > 0) {
                var path = pending.Dequeue();
                foreach (var next in Match(element, path.End, caller)) {
                    if (seen.Add(next.End))
                        pending.Enqueue(new Path(next.End, ChildSequence.Concat(path.Children, next.Children)));
                }

                yield return path;
            }
        }

        /// <summary>入力位置と空一致の可否を、入力を進めた反復回数ごとに追跡します。</summary>
        private IEnumerable<Path> MatchBoundedOrDependentRepetition(
            AbnfRepetition repetition, int offset, RuleState caller, bool stable, int maximumElementWidth = 0, int? requiredEnd = null)
        {
            List<(Path Path, bool CanPad)> paths = [(new Path(offset, null), false)];
            List<(Path Path, bool CanPad)> nextPaths = [];
            var seen = new HashSet<(int End, bool CanPad)>();
            // 下限を満たした経路は、上限に達する可能性がなければ反復回数を区別する必要がありません。
            var satisfiedEnds = stable && (repetition.Maximum is null || repetition.Maximum >= _source.Length - offset)
                ? new HashSet<int>() : null;
            // 反復回数によって到達可否は変わりますが、安定した要素の一致候補は入力位置で決まります。
            var cachedMatches = stable && satisfiedEnds is null
                ? new Dictionary<int, (Path[] Paths, bool CanPad)>() : null;
            // count は入力位置が進んだ反復だけを数える。空一致で下限を補えるかは経路ごとに記録する。
            for (var count = 0; paths.Count > 0; count++) {
                nextPaths.Clear();
                seen.Clear();
                var canConsume = repetition.Maximum is null || count < repetition.Maximum;
                // 残り回数をすべて最大幅で進めても、要求された終了位置に届かない経路を省きます。
                var earliestPossibleEnd = maximumElementWidth > 0
                    ? (requiredEnd ?? _source.Length) - (repetition.Maximum!.Value - count) * maximumElementWidth : 0;
                foreach (var (path, canPad) in paths) {
                    if (path.End < earliestPossibleEnd || satisfiedEnds?.Contains(path.End) == true)
                        continue;

                    Path[] matches = [];
                    var allowsPadding = canPad;
                    if (canConsume) {
                        if (cachedMatches is null || !cachedMatches.TryGetValue(path.End, out var cached)) {
                            var candidates = Match(repetition.Element, path.End, caller);
                            matches = candidates as Path[] ?? candidates.ToArray();
                            var hasEmptyMatch = false;
                            foreach (var next in matches) {
                                if (next.End == path.End) {
                                    hasEmptyMatch = true;
                                    break;
                                }
                            }
                            cached = (matches, hasEmptyMatch);
                            cachedMatches?.Add(path.End, cached);
                        }

                        // 経路の途中に空一致があれば、反復の下限に足りない回数を補える。
                        matches = cached.Paths;
                        allowsPadding |= cached.CanPad;
                    }
                    if (count >= repetition.Minimum || allowsPadding) {
                        satisfiedEnds?.Add(path.End);
                        yield return path;
                    }

                    // 入力が進む経路を次の反復へ渡し、上限なしの反復でも同じ位置で回り続けるのを防ぐ。
                    foreach (var next in matches) {
                        // 終了位置が同じでも、空一致で下限を補える経路は区別する。
                        var key = (next.End, allowsPadding);
                        if (next.End > path.End && (requiredEnd is null || next.End <= requiredEnd) && seen.Add(key)) {
                            nextPaths.Add((
                                new Path(next.End, ChildSequence.Concat(path.Children, next.Children)), allowsPadding));
                        }
                    }
                }

                (paths, nextPaths) = (nextPaths, paths);
            }
        }

        private readonly record struct RepeatedExpression(
            Rule? Rule, IReadOnlyList<AbnfExpression> Elements, AbnfExpression? Expression = null, int FirstResultIndex = 0);

        /// <summary>反復の候補と、その位置を最後に展開した時点の探索範囲を保持します。</summary>
        private readonly record struct RepetitionStep(
            Path Path, RuleState? Target = null, int DiscoveredCount = 0);

        /// <summary>規則を参照する式を同じ開始位置から反復したときの探索順と到達済みの位置です。</summary>
        private sealed class ReferencedRepetition(int offset)
        {
            public List<RepetitionStep> Steps { get; } = [new RepetitionStep(new Path(offset, null))];
            public HashSet<int> Seen { get; } = [offset];
            public int FirstChanged { get; set; }
            public RepetitionSuffixes? Suffixes { get; set; }
            public ConcatenationStage[]? SuffixChain { get; set; }
        }
    }
}
