using DbRipple.Contracts;
using DbRipple.Core.Catalog;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace DbRipple.Analysis;

/// <summary>EXEC 판정에 쓰는 사실 하나(규칙 ID와 설명).</summary>
public sealed record ProcedureFinding(string RuleId, string Detail);

/// <summary>프로시저 정의의 매개변수 하나.</summary>
public sealed record ProcedureParameterInfo(string Name, bool HasDefault, bool IsOutput, bool IsReadOnly);

/// <summary>
/// 저장 프로시저 하나를 펼쳐 분석한 결과(2026-11-13, EXEC 미리보기). Opaque면(본문 없음·파싱 실패) 나머지는 비어 있다.
/// Resolved = 동적 SQL이 없고 안쪽 호출을 모두 펼쳤다(쓰기 대상을 다 안다).
/// </summary>
public sealed record ProcedureStaticInfo
{
    public required string Procedure { get; init; }
    public bool Opaque { get; init; }
    public bool Resolved { get; init; }
    public IndependentDelete? FirstIndependentDelete { get; init; }
    public IReadOnlyList<ProcedureParameterInfo> Parameters { get; init; } = [];
    public IReadOnlyList<string> WriteTargets { get; init; } = [];
    public IReadOnlyList<string> ExpandedCalls { get; init; } = [];
    public IReadOnlyList<string> UnresolvedCalls { get; init; } = [];
    public IReadOnlyList<string> External { get; init; } = [];
    public IReadOnlyList<TableColumn> NondeterministicWrites { get; init; } = [];
    /// <summary>예상값이 아닌 값으로 쓰는 (테이블, 열)(펼친 안쪽 포함). 배치의 앞 문장이 같은 열을 예상값으로 표시했으면 그 표시를 지운다(2026-12-10).</summary>
    public IReadOnlyList<TableColumn> StrictWrites { get; init; } = [];
    /// <summary>반환 값이 실행마다 달라질 수 있음(2026-11-17, ReturnValues.Judge): 값 있는 RETURN이 모두 정수 리터럴이거나 순수한 IDENTITY·비결정 원천 식이고, 원천 식이 하나 이상.</summary>
    public bool ReturnValueNondeterministic { get; init; }
    /// <summary>대상 프로시저가 리터럴로 돌려줄 수 있는 값(0 포함, 오름차순). ReturnValueNondeterministic일 때 [적용]이 이 값은 그대로 비교한다.</summary>
    public IReadOnlyList<int> LiteralReturnValues { get; init; } = [];
    /// <summary>거부 사실(규칙 ID별로 묶는 것은 호출자).</summary>
    public IReadOnlyList<ProcedureFinding> Rejects { get; init; } = [];
    /// <summary>경고 사실.</summary>
    public IReadOnlyList<ProcedureFinding> Warnings { get; init; } = [];
}

/// <summary>
/// 저장 프로시저 본문 정적 분석(트리거 분석과 EXEC 미리보기가 함께 쓴다). 이름 해석: 스키마가 있으면 그대로, 없으면 부르는 모듈의 스키마, dbo 순(Q4).
/// 안쪽 호출은 깊이 <see cref="MaxProcedureDepth"/>까지 따라간다(대상 프로시저 = 깊이 1).
/// </summary>
public sealed class ProcedureAnalyzer
{
    /// <summary>펼치기 깊이 상한(트리거·EXEC 문장이 직접 부르는 프로시저가 1).</summary>
    public const int MaxProcedureDepth = 4;

    readonly ProcedureExpander expander;
    readonly DbCatalog catalog;

    public ProcedureAnalyzer(DbCatalog catalog) : this(catalog, new TableResolver(catalog)) { }

    internal ProcedureAnalyzer(DbCatalog catalog, TableResolver resolver)
    {
        this.catalog = catalog;
        expander = new ProcedureExpander(catalog, resolver);
    }

    /// <summary>카탈로그 사용자 프로시저 찾기(3·4부분 이름은 null).</summary>
    public CatalogModule? Find(SchemaObjectName name, string callerSchema) => expander.Index.Find(name, callerSchema);

    /// <summary>프로시저를 깊이 1부터 펼친다. 대상의 매개변수도 읽는다.</summary>
    public ProcedureStaticInfo Analyze(CatalogModule module)
    {
        var name = module.Schema + "." + module.Name;
        var body = ProcedureExpander.ParseBody(module);
        if (body is null) return new ProcedureStaticInfo { Procedure = name, Opaque = true };

        var parameters = body.Parameters.Select(p => new ProcedureParameterInfo(
            p.VariableName.Value, p.Value is not null, p.Modifier == ParameterModifier.Output, p.Modifier == ParameterModifier.ReadOnly)).ToList();
        var e = expander.ExpandModule(module, 1, []);
        var a = e.Parsed!;
        var judged = a.Return ?? ReturnValues.Judge(body, a.CallReturns);
        return new ProcedureStaticInfo
        {
            Procedure = name,
            Resolved = e.Resolved,
            FirstIndependentDelete = e.Resolved ? EntryDeletePlanner.Find(module, body, catalog) : null,
            Parameters = parameters,
            WriteTargets = a.WriteTargets.ToList(),
            ExpandedCalls = a.Modules.Where(m => !m.Equals(name, StringComparison.OrdinalIgnoreCase)).ToList(),
            UnresolvedCalls = a.UnresolvedNames.ToList(),
            External = a.External.ToList(),
            NondeterministicWrites = a.MarkedWrites(),
            StrictWrites = a.StrictWrites.OrderBy(w => w.Table, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Column, StringComparer.OrdinalIgnoreCase).ToList(),
            ReturnValueNondeterministic = judged.Nondeterministic,
            LiteralReturnValues = judged.Literals,
            Rejects = a.ExecRejects.ToList(),
            Warnings = a.ExecWarnings.ToList(),
        };
    }
}

/// <summary>프로시저 본문 하나를 분석한 결과. Parsed는 본문을 읽은 경우의 누적값(못 펼쳤어도 외부 부작용·트랜잭션 제어는 합친다), Resolved는 쓰기 대상을 다 안다는 뜻.</summary>
/// PathDependent = 하위 어딘가에서 재귀(호출 경로 스택)에 걸려 결과가 경로에 따라 다르다(메모하지 않는다).
internal readonly record struct Expansion(bool Resolved, Accumulator? Parsed, bool PathDependent = false);

/// <summary>
/// 카탈로그 프로시저 이름 색인. 키는 (스키마, 이름) 쌍이다(문자열로 이으면 "a.b"+"c"와 "a"+"b.c"가 겹친다).
/// 대소문자만 다른 이름이 여럿이면(대소문자 구분 정렬 DB) 어느 것이 불릴지 정하지 않고 찾지 못한 것으로 본다(닫힌 쪽).
/// 스키마 없는 sp_ 이름은 SQL Server가 master(sys)를 먼저 찾으므로 카탈로그 사용자 프로시저로 해석하지 않는다.
/// </summary>
internal sealed class ProcedureIndex(DbCatalog catalog)
{
    sealed class KeyComparer : IEqualityComparer<(string Schema, string Name)>
    {
        public bool Equals((string Schema, string Name) x, (string Schema, string Name) y) =>
            StringComparer.OrdinalIgnoreCase.Equals(x.Schema, y.Schema) && StringComparer.OrdinalIgnoreCase.Equals(x.Name, y.Name);
        public int GetHashCode((string Schema, string Name) k) =>
            HashCode.Combine(StringComparer.OrdinalIgnoreCase.GetHashCode(k.Schema), StringComparer.OrdinalIgnoreCase.GetHashCode(k.Name));
    }

    readonly Dictionary<(string Schema, string Name), List<CatalogModule>> byName = catalog.ProcedureModules
        .GroupBy(m => (m.Schema, m.Name), new KeyComparer())
        .ToDictionary(g => g.Key, g => g.ToList(), new KeyComparer());

    /// <summary>스키마 없는 sp_ 이름(시스템 프로시저가 먼저 해석됨).</summary>
    public static bool IsUnqualifiedSystemName(SchemaObjectName n) =>
        n.SchemaIdentifier == null && n.DatabaseIdentifier == null && n.ServerIdentifier == null
        && n.BaseIdentifier.Value.StartsWith("sp_", StringComparison.OrdinalIgnoreCase);

    public CatalogModule? Find(SchemaObjectName n, string callerSchema)
    {
        if (n.ServerIdentifier != null || n.DatabaseIdentifier != null) return null; // 다른 DB·서버(현재 DB 이름이어도 확인하지 않음, 닫힌 쪽)
        if (IsUnqualifiedSystemName(n)) return null;
        var name = n.BaseIdentifier.Value;
        if (n.SchemaIdentifier != null) return One(n.SchemaIdentifier.Value, name);
        if (byName.ContainsKey((callerSchema, name))) return One(callerSchema, name); // 부르는 스키마에 있으면(모호해도) dbo로 넘어가지 않는다
        return One("dbo", name);
    }

    // 동의어와 이름이 겹치면(대소문자 무시) 대소문자 구분 정렬 DB에서 동의어가 실행될 수 있어 찾지 못한 것으로 본다(2026-11-13).
    CatalogModule? One(string schema, string name) =>
        byName.TryGetValue((schema, name), out var l) && l.Count == 1 && !catalog.IsSynonymName(schema, name) ? l[0] : null;
}

/// <summary>
/// 프로시저 펼치기(인계 1). 결과는 (모듈, 깊이)로 메모한다(검토 2026-11-13: 메모 없이 호출 수의 거듭제곱). 깊이 상한 판정은 깊이로만 정해지고,
/// 재귀(스택) 판정은 경로에 따라 다르므로 하위에서 재귀를 만난 결과는 메모하지 않는다. 메모한 Accumulator는 읽기만 한다(Merge는 받는 쪽만 바꾼다).
/// </summary>
internal sealed class ProcedureExpander(DbCatalog catalog, TableResolver resolver)
{
    public readonly ProcedureIndex Index = new(catalog);
    readonly Dictionary<(int ObjectId, int Depth), Expansion> memo = [];
    FunctionGate? functions;
    FunctionGate Functions => functions ??= new FunctionGate(catalog, resolver, Index);

    public static ProcedureStatementBody? ParseBody(CatalogModule module)
    {
        if (module.Definition is null) return null;
        TSqlFragment? fragment;
        IList<ParseError> errors;
        try { fragment = SqlSyntax.Parse(module.Definition, out errors); }
        catch (Exception) { return null; }
        if (fragment is null || errors.Count > 0) return null;
        var finder = new ProcedureFinder();
        fragment.Accept(finder);
        return finder.Statements.Count == 1 && finder.Statements[0].StatementList is not null ? finder.Statements[0] : null;
    }

    public Expansion Expand(SchemaObjectName call, string callerSchema, int depth, HashSet<int> stack)
    {
        var module = Index.Find(call, callerSchema);
        if (module is null) return new(false, null);
        return ExpandModule(module, depth, stack);
    }

    public Expansion ExpandModule(CatalogModule module, int depth, HashSet<int> stack)
    {
        if (depth > ProcedureAnalyzer.MaxProcedureDepth) return new(false, null);
        if (stack.Contains(module.ObjectId)) return new(false, null, PathDependent: true);
        if (memo.TryGetValue((module.ObjectId, depth), out var hit)) return hit;
        if (ParseBody(module) is not { } proc) return memo[(module.ObjectId, depth)] = new(false, null);

        var name = module.Schema + "." + module.Name;
        var a = new Accumulator(module.Schema, resolver, catalog, Index);
        a.Modules.Add(name);
        var body = proc.StatementList;
        body.Accept(new CtePrepass(a.CteDefinitions));
        // 변수를 거친 비결정 쓰기(SET @t = GETDATE(); UPDATE … SET c = @t)도 잡는다(2026-11-17). 매개변수는 입력 값이 있어 원천으로 보지 않는다.
        var writes = VariableFlow.Analyze(body, identity: false, proc.Parameters.Select(p => p.VariableName.Value));
        body.Accept(new BodyVisitor(a, writes));
        var rules = new ExecRulesVisitor(a, name, Functions);
        body.Accept(rules);
        rules.Finish(body);

        // (d) WITH EXECUTE AS OWNER·SELF·사용자: 실행 사용자 권한 밖에서 돈다(CALLER만 허용).
        foreach (var o in proc.Options.OfType<ExecuteAsProcedureOption>())
            if (o.ExecuteAs.ExecuteAsOption != ExecuteAsOption.Caller)
                a.ExecRejects.Add(new(AnalysisRules.RejectProcExecuteAs, $"{name}: WITH EXECUTE AS {o.ExecuteAs.ExecuteAsOption.ToString().ToUpperInvariant()}"));
        if (proc.ProcedureReference?.Number is not null)
            a.ExecRejects.Add(new(AnalysisRules.RejectProcCallForm, $"{name}: 번호 프로시저(;n)"));
        if (a.DynamicSql)
            a.ExecRejects.Add(new(AnalysisRules.RejectProcDynamicSql, name));

        var resolved = !a.DynamicSql;
        var pathDependent = false;
        stack.Add(module.ObjectId);
        foreach (var (callName, node) in a.Calls.DistinctBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList())
        {
            var inner = Expand(node, module.Schema, depth + 1, stack);
            pathDependent |= inner.PathDependent;
            a.CallReturns[callName] = inner.Resolved ? inner.Parsed?.Return : null;   // 펼치지 못한 안쪽은 판정 없음(엄격)
            if (inner.Parsed is { } p) a.Merge(p);
            if (!inner.Resolved)
            {
                var found = Index.Find(node, module.Schema);
                a.UnresolvedNames.Add(found is null ? callName : found.Schema + "." + found.Name);
            }
            resolved &= inner.Resolved;
        }
        stack.Remove(module.ObjectId);
        a.Return = ReturnValues.Judge(proc, a.CallReturns);
        var result = new Expansion(resolved, a, pathDependent);
        if (!pathDependent) memo[(module.ObjectId, depth)] = result;
        return result;
    }
}

/// <summary>
/// 프로시저 본문의 사용자 정의 함수 호출 판정(2026-11-13). T-SQL 함수는 언어 규칙상 테이블에 쓸 수 없다(테이블 변수만).
/// 그래서 CLR이 아니고, 본문을 읽을 수 있고, CALLER로 돌고, 본문에 외부 부작용(확장 프로시저·OPENQUERY·다른 DB 이름 등)·동적 SQL·프로시저 호출이 없고,
/// 안쪽 함수도 같은 조건이면 허용한다. 카탈로그에 함수 목록이 없으면(예전 기준선) 판정할 수 없어 거부한다(닫힌 쪽).
/// 결과는 함수마다 메모한다. 재귀 함수 사슬은 거부한다.
/// </summary>
internal sealed class FunctionGate(DbCatalog catalog, TableResolver resolver, ProcedureIndex procedures)
{
    const int MaxDepth = ProcedureAnalyzer.MaxProcedureDepth;

    readonly Dictionary<(string Schema, string Name), List<CatalogFunction>> byName = catalog.FunctionModules
        .GroupBy(f => (Schema: f.Schema.ToUpperInvariant(), Name: f.Name.ToUpperInvariant()))
        .ToDictionary(g => g.Key, g => g.ToList());
    readonly Dictionary<int, string?> memo = [];
    readonly Dictionary<(string Schema, string Name), List<CatalogView>> views = catalog.ViewModules
        .GroupBy(v => (Schema: v.Schema.ToUpperInvariant(), Name: v.Name.ToUpperInvariant()))
        .ToDictionary(g => g.Key, g => g.ToList());

    /// <summary>프로시저 본문이 읽거나 쓰는 이름 하나를 판정한다(<see cref="CheckName"/>). ctes는 그 모듈의 CTE 이름.</summary>
    public string? CheckNameReference(SchemaObjectName so, string moduleSchema, IReadOnlyDictionary<string, List<QueryExpression>> ctes) =>
        CheckName(so, moduleSchema, ctes, 1, []);

    /// <summary>
    /// 읽거나 쓰는 이름 하나(2026-11-13): 동의어(가리키는 개체를 판정하지 않으므로 거부, 보안 검토 review-fn-2), tempdb 영구 개체(외부로 보지 않으므로 거부),
    /// 테이블의 계산 열·DEFAULT·CHECK가 부르는 함수, 뷰 본문(안쪽 뷰·함수 포함). 거부 이유, 판정할 것이 없으면 null.
    /// #임시·@변수·CTE 이름은 건너뛴다. 다른 DB·서버 이름은 BodyVisitor가 외부 부작용으로 표시한다.
    /// 스키마 없는 이름은 부르는 모듈 스키마와 dbo를 모두 본다(실제 해석 순서는 DB로 확인하지 않아 닫힌 쪽).
    /// </summary>
    string? CheckName(SchemaObjectName so, string moduleSchema, IReadOnlyDictionary<string, List<QueryExpression>> ctes, int depth, HashSet<int> stack)
    {
        var name = so.BaseIdentifier.Value;
        if (name.StartsWith('#') || name.StartsWith('@') || so.ServerIdentifier != null) return null;
        if (so.DatabaseIdentifier != null)
            return so.DatabaseIdentifier.Value.Equals("tempdb", StringComparison.OrdinalIgnoreCase) ? $"tempdb 영구 개체 {SqlSyntax.Name(so)}(판정할 수 없음)" : null;
        if (so.SchemaIdentifier == null && ctes.ContainsKey(name)) return null;
        if (SynonymClash(so.SchemaIdentifier?.Value, name, moduleSchema)) return $"동의어 {SqlSyntax.Name(so)}(가리키는 개체를 판정하지 않음)";
        if (CheckTable(so.SchemaIdentifier?.Value, name, moduleSchema, depth, stack) is { } tableWhy) return tableWhy;
        if (!catalog.ViewsKnown) return null;
        var (v, ambiguous) = FindView(so.SchemaIdentifier?.Value, name, moduleSchema);
        if (ambiguous) return $"뷰 {SqlSyntax.Name(so)}: 같은 이름이 부르는 모듈 스키마와 dbo에 모두 있어 모호함";
        if (v is null) return null;
        if (stack.Contains(v.ObjectId)) return $"뷰 {SqlSyntax.Name(so)}: 순환 참조";
        return CheckView(v, depth, stack) is { } why ? $"뷰 {SqlSyntax.Name(so)}: {why}" : null;
    }

    string? CheckTable(string? schema, string name, string callerSchema, int depth, HashSet<int> stack)
    {
        if (name.StartsWith('#') || name.StartsWith('@')) return null;
        bool SameTable(string tSchema, string tName) => tName.Equals(name, StringComparison.OrdinalIgnoreCase)
            && (schema is not null ? tSchema.Equals(schema, StringComparison.OrdinalIgnoreCase)
                : tSchema.Equals(callerSchema, StringComparison.OrdinalIgnoreCase) || tSchema.Equals("dbo", StringComparison.OrdinalIgnoreCase));
        // 인덱싱된 뷰: 기준 테이블에 쓰면 뷰가 갱신되며 뷰 안의 함수가 실행된다(2026-11-13). 읽기에도 보는 것은 닫힌 쪽.
        if (catalog.ViewsKnown)
            foreach (var iv in catalog.IndexedViewModules.Where(iv => SameTable(iv.TableSchema, iv.TableName)))
            {
                var (v, _) = FindView(iv.ViewSchema, iv.ViewName, iv.ViewSchema);
                if (v is null) return $"테이블 {iv.TableSchema}.{iv.TableName}의 인덱싱된 뷰 {iv.ViewSchema}.{iv.ViewName}: 카탈로그에 뷰 본문이 없음";
                if (stack.Contains(v.ObjectId)) continue; // 지금 판정 중인 그 뷰 자신(뷰가 기준 테이블을 읽는 것은 당연하다)
                if (CheckView(v, depth, stack) is { } ivWhy) return $"테이블 {iv.TableSchema}.{iv.TableName}의 인덱싱된 뷰 {iv.ViewSchema}.{iv.ViewName}: {ivWhy}";
            }
        // 계산 열 정의 안의 메서드 호출(CLR 형식 메서드·속성): 함수 의존에 잡히지 않으므로 정의를 파싱해 본다(2026-11-13).
        // 스키마로 한정한 함수 호출(dbo.f())은 TableFunctions가 맡으므로 여기서는 판정할 수 없는 형태만 거부한다.
        foreach (var cc in catalog.ComputedColumnModules.Where(cc => SameTable(cc.TableSchema, cc.TableName)))
            if (ComputedColumnProblem(cc) is { } ccWhy) return $"테이블 {cc.TableSchema}.{cc.TableName}의 계산 열 {cc.Column}: {ccWhy}";
        if (catalog.TableFunctionModules.Count == 0) return null;
        var deps = catalog.TableFunctionModules.Where(d => d.TableName.Equals(name, StringComparison.OrdinalIgnoreCase)
            && (schema is not null ? d.TableSchema.Equals(schema, StringComparison.OrdinalIgnoreCase)
                : d.TableSchema.Equals(callerSchema, StringComparison.OrdinalIgnoreCase) || d.TableSchema.Equals("dbo", StringComparison.OrdinalIgnoreCase)));
        foreach (var d in deps)
        {
            var display = (d.ReferencedDatabase is { } db ? db + "." : "") + (d.FunctionSchema ?? "dbo") + "." + d.FunctionName;
            if (d.ReferencedDatabase is not null) return $"테이블 {d.TableSchema}.{d.TableName}의 계산 열·제약이 다른 DB 함수 {display}를 부름";
            if (!catalog.FunctionsKnown) return $"테이블 {d.TableSchema}.{d.TableName}의 계산 열·제약이 함수 {display}를 부르는데 함수 정보가 없음";
            if (SynonymClash(d.FunctionSchema ?? "dbo", d.FunctionName, d.TableSchema)) return $"테이블 {d.TableSchema}.{d.TableName}의 계산 열·제약 함수 {display}: 동의어와 이름이 겹침";
            var f = One(d.FunctionSchema ?? "dbo", d.FunctionName);
            if (f is null) return $"테이블 {d.TableSchema}.{d.TableName}의 계산 열·제약 함수 {display}: 카탈로그에 없거나 이름이 모호함";
            if (stack.Contains(f.ObjectId)) return $"테이블 {d.TableSchema}.{d.TableName}의 계산 열·제약 함수 {display}: 순환(판정 중인 함수를 다시 부름)";
            if (CheckFunction(f, depth, stack) is { } why) return $"테이블 {d.TableSchema}.{d.TableName}의 계산 열·제약 함수 {display}: {why}";
        }
        return null;
    }

    readonly Dictionary<CatalogComputedColumn, string?> computedMemo = [];

    string? ComputedColumnProblem(CatalogComputedColumn cc)
    {
        if (computedMemo.TryGetValue(cc, out var hit)) return hit;
        string? why;
        if (Parse("SELECT " + cc.Definition + ";") is not { } fragment) why = "정의 파싱 실패";
        else
        {
            var calls = new FunctionCallCollector();
            fragment.Accept(calls);
            // 한 부분 대상(MultiPart가 아님)은 스키마.함수 호출이라 TableFunctions가 판정한다. 열.메서드()는 스키마 이름이 열 이름이라 함수 목록에 없다.
            var tableColumns = catalog.Tables.Where(t => t.Schema.Equals(cc.TableSchema, StringComparison.OrdinalIgnoreCase) && t.Name.Equals(cc.TableName, StringComparison.OrdinalIgnoreCase))
                .SelectMany(t => catalog.Columns.Where(c => c.ObjectId == t.ObjectId).Select(c => c.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var columnMethod = calls.Calls.FirstOrDefault(c => c.MultiPart || (c.Schema is { } s && tableColumns.Contains(s)));
            // 계산 열은 다른 테이블을 가리킬 수 없고 열을 테이블 이름으로 한정하지도 않는다. 두 부분 이상인 열 참조([col].[Prop])는 CLR 형식 속성 접근이다.
            var props = new ColumnPathCollector();
            fragment.Accept(props);
            why = calls.Unjudgeable.Count > 0 ? calls.Unjudgeable[0]
                : columnMethod != default ? $"열 메서드 호출 {columnMethod.Display}(CLR 형식 메서드일 수 있어 판정할 수 없음)"
                : props.First is { } p ? $"열 속성 접근 {p}(CLR 형식 속성일 수 있어 판정할 수 없음)"
                : null;
        }
        computedMemo[cc] = why;
        return why;
    }

    (CatalogView? View, bool Ambiguous) FindView(string? schema, string name, string callerSchema)
    {
        CatalogView? OneView(string s) => views.TryGetValue((s.ToUpperInvariant(), name.ToUpperInvariant()), out var l) && l.Count == 1 ? l[0] : null;
        if (schema is not null) return (OneView(schema), false);
        var own = OneView(callerSchema);
        var dbo = OneView("dbo");
        if (own is not null && dbo is not null && own.ObjectId != dbo.ObjectId) return (null, true);
        return (own ?? dbo, false);
    }

    string? CheckView(CatalogView v, int depth, HashSet<int> stack)
    {
        if (memo.TryGetValue(v.ObjectId, out var hit)) return hit;
        if (depth > MaxDepth) return $"뷰·함수 중첩 깊이 상한 {MaxDepth} 초과";
        string? why;
        if (v.Definition is null) why = "뷰 본문을 읽을 수 없음(암호화)";
        else if (Parse(v.Definition) is not { } fragment) why = "뷰 본문 파싱 실패";
        else why = InspectFragment(fragment, v.Schema, v.ObjectId, depth, stack);
        memo[v.ObjectId] = why;
        return why;
    }

    static TSqlFragment? Parse(string definition)
    {
        try { var f = SqlSyntax.Parse(definition, out var errors); return errors.Count > 0 ? null : f; }
        catch (Exception) { return null; }
    }

    /// <summary>거부 이유. 허용이면 null. schema가 null이면 부르는 모듈 스키마, 없으면 dbo에서 찾는다(테이블 값 함수의 한 부분 이름).</summary>
    public string? Check(string? schema, string name, string callerSchema)
    {
        if (!catalog.FunctionsKnown) return "카탈로그에 함수 정보가 없음(기준선을 다시 만들면 읽는다)";
        if (SynonymClash(schema, name, callerSchema)) return "동의어와 이름이 겹침(대소문자 구분 정렬에서 다른 개체가 실행될 수 있음)";
        var f = Find(schema, name, callerSchema);
        if (f is null) return "카탈로그에 없는 함수이거나 이름이 모호함";
        return CheckFunction(f, 1, []);
    }

    // 한 부분 이름(테이블 값 함수)은 부르는 모듈 스키마와 dbo 후보가 둘 다 있으면 실제 해석 순서를 몰라 모호로 본다(검토 2026-11-13).
    CatalogFunction? Find(string? schema, string name, string callerSchema)
    {
        if (schema is not null) return One(schema, name);
        var own = One(callerSchema, name);
        var dbo = One("dbo", name);
        if (own is not null && dbo is not null && own.ObjectId != dbo.ObjectId) return null;
        return own ?? dbo;
    }

    bool SynonymClash(string? schema, string name, string callerSchema) =>
        schema is not null ? catalog.IsSynonymName(schema, name) : catalog.IsSynonymName(callerSchema, name) || catalog.IsSynonymName("dbo", name);

    CatalogFunction? One(string schema, string name) =>
        byName.TryGetValue((schema.ToUpperInvariant(), name.ToUpperInvariant()), out var l) && l.Count == 1 ? l[0] : null;

    string? CheckFunction(CatalogFunction f, int depth, HashSet<int> stack)
    {
        if (memo.TryGetValue(f.ObjectId, out var hit)) return hit;
        if (depth > MaxDepth) return $"함수 중첩 깊이 상한 {MaxDepth} 초과";
        var why = Inspect(f, depth, stack);
        memo[f.ObjectId] = why;
        return why;
    }

    string? Inspect(CatalogFunction f, int depth, HashSet<int> stack)
    {
        if (!f.IsTSql) return "CLR 함수";
        if (f.Definition is null) return "본문을 읽을 수 없음(암호화)";
        if (!f.ExecuteAsCaller) return "EXECUTE AS 함수(CALLER가 아님)";
        if (Parse(f.Definition) is not { } fragment) return "본문 파싱 실패";
        return InspectFragment(fragment, f.Schema, f.ObjectId, depth, stack);
    }

    /// <summary>함수·뷰 본문 공통 판정: 외부 부작용·동적 SQL·프로시저 호출·판정할 수 없는 호출 형태, 안쪽 함수와 읽는 뷰(재귀적으로).</summary>
    string? InspectFragment(TSqlFragment fragment, string moduleSchema, int objectId, int depth, HashSet<int> stack)
    {
        var a = new Accumulator(moduleSchema, resolver, catalog, procedures);
        fragment.Accept(new BodyVisitor(a));
        if (a.External.Count > 0) return "외부 부작용: " + string.Join(", ", a.External);
        if (a.DynamicSql) return "동적 SQL";
        if (a.Calls.Count > 0) return "프로시저 호출: " + string.Join(", ", a.Calls.Select(c => c.Name));

        var inner = new FunctionCallCollector();
        fragment.Accept(inner);
        if (inner.Unjudgeable.Count > 0) return inner.Unjudgeable[0];
        var refs = new NamedReferenceCollector();
        fragment.Accept(refs);
        var ctes = new Dictionary<string, List<QueryExpression>>(StringComparer.OrdinalIgnoreCase);
        fragment.Accept(new CtePrepass(ctes));
        stack.Add(objectId);
        try
        {
            foreach (var call in inner.Calls)
            {
                if (call.Schema is null && call.MultiPart) return $"안쪽 함수 {call.Display}: 다른 DB 함수이거나 열 메서드";
                if (SynonymClash(call.Schema, call.Name, moduleSchema)) return $"안쪽 함수 {call.Display}: 동의어와 이름이 겹침";
                var g = Find(call.Schema, call.Name, moduleSchema);
                if (g is null) return $"안쪽 함수 {call.Display}: 카탈로그에 없거나 이름이 모호함";
                if (stack.Contains(g.ObjectId)) return $"안쪽 함수 {call.Display}: 재귀 함수";
                if (CheckFunction(g, depth + 1, stack) is { } why) return $"안쪽 함수 {call.Display}: {why}";
            }
            foreach (var r in refs.Refs)
                if (CheckName(r.SchemaObject, moduleSchema, ctes, depth + 1, stack) is { } why) return $"읽는 {why}";
        }
        finally { stack.Remove(objectId); }
        return null;
    }
}

/// <summary>두 부분 이상인 열 참조(계산 열 정의 안에서는 CLR 형식 속성 접근)의 첫 번째.</summary>
internal sealed class ColumnPathCollector : TSqlFragmentVisitor
{
    public string? First;
    public override void Visit(ColumnReferenceExpression node)
    {
        if (First is null && node.MultiPartIdentifier is { Count: > 1 } m) First = string.Join('.', m.Identifiers.Select(i => i.Value));
    }
}

/// <summary>본문에서 사용자 정의 함수 호출을 모은다: 스키마로 한정한 스칼라 함수 호출, sys가 아닌 테이블 값 함수.</summary>
internal sealed class FunctionCallCollector : TSqlFragmentVisitor
{
    /// <summary>MultiPart = 두 부분 이상 대상(다른 DB 함수, 열의 xml·CLR 형식 메서드)이라 판정할 수 없는 호출.</summary>
    public readonly record struct Call(string? Schema, string Name, string Display, bool MultiPart);

    public readonly List<Call> Calls = [];
    /// <summary>판정할 수 없어 거부할 이유(CLR 사용자 형식 메서드·속성, xml이 아닌 식 메서드, 트랜잭션 상태 읽기).</summary>
    public readonly List<string> Unjudgeable = [];

    public override void Visit(UserDefinedTypePropertyAccess node) => Unjudgeable.Add(ExecRulesVisitor.UdtPropertyReason);

    public override void Visit(GlobalVariableExpression node)
    {
        if (node.Name.Equals("@@TRANCOUNT", StringComparison.OrdinalIgnoreCase)) Unjudgeable.Add("함수 본문이 @@TRANCOUNT를 읽음(도구 트랜잭션 안이라 값이 원본과 다름)");
    }

    public override void Visit(FunctionCall node)
    {
        if (node.CallTarget is null && node.FunctionName.Value.Equals("XACT_STATE", StringComparison.OrdinalIgnoreCase))
            Unjudgeable.Add("함수 본문이 XACT_STATE()를 읽음(도구 트랜잭션 안이라 값이 원본과 다름)");
        if (ExecRulesVisitor.UnjudgeableCallTarget(node) is { } why) { Unjudgeable.Add(why); return; }
        if (node.CallTarget is not MultiPartIdentifierCallTarget t) return;
        var ids = t.MultiPartIdentifier.Identifiers;
        var display = string.Join('.', ids.Select(i => i.Value)) + "." + node.FunctionName.Value;
        Calls.Add(ids.Count == 1 ? new(ids[0].Value, node.FunctionName.Value, display, false) : new(null, node.FunctionName.Value, display, true));
    }

    public override void Visit(SchemaObjectFunctionTableReference node)
    {
        var so = node.SchemaObject;
        if (string.Equals(so.SchemaIdentifier?.Value, "sys", StringComparison.OrdinalIgnoreCase)) return;
        var multi = so.DatabaseIdentifier != null || so.ServerIdentifier != null;
        Calls.Add(new(multi ? null : so.SchemaIdentifier?.Value, so.BaseIdentifier.Value, SqlSyntax.Name(so), multi));
    }
}

internal sealed class ProcedureFinder : TSqlFragmentVisitor
{
    public readonly List<ProcedureStatementBody> Statements = [];
    public override void Visit(CreateProcedureStatement node) => Statements.Add(node);
    public override void Visit(AlterProcedureStatement node) => Statements.Add(node);
    public override void Visit(CreateOrAlterProcedureStatement node) => Statements.Add(node);
}

internal sealed class Accumulator(string moduleSchema, TableResolver resolver, DbCatalog catalog, ProcedureIndex procedures)
{
    public readonly string TriggerSchema = moduleSchema;
    public readonly TableResolver Resolver = resolver;
    public readonly DbCatalog Catalog = catalog;
    public readonly ProcedureIndex Procedures = procedures;
    public readonly SortedSet<string> WriteTargets = new(StringComparer.OrdinalIgnoreCase);
    public readonly SortedSet<string> ProcedureCalls = new(StringComparer.OrdinalIgnoreCase);
    public readonly SortedSet<string> External = new(StringComparer.OrdinalIgnoreCase);
    public readonly HashSet<TableColumn> NondeterministicWrites = [];
    /// <summary>예상값이 아닌 값으로 쓰는 (테이블, 열). 본문 안 같은 (테이블, 열)에 이런 쓰기가 섞이면 예상값 표시를 지운다(<see cref="MarkedWrites"/>, 2026-12-10).</summary>
    public readonly HashSet<TableColumn> StrictWrites = [];
    public readonly Dictionary<string, List<QueryExpression>> CteDefinitions = new(StringComparer.OrdinalIgnoreCase);
    public bool DynamicSql;
    public bool Rollback;
    public bool TransactionControl;
    /// <summary>이름 해석 전 프로시저 호출(이름 그대로, 구문 노드). ProcedureCalls와 같은 이름들이다.</summary>
    public readonly List<(string Name, SchemaObjectName Node)> Calls = [];

    // ---- EXEC 미리보기 전용(트리거 분석은 쓰지 않는다) ----
    /// <summary>본문을 읽은 프로시저 "스키마.이름"(자신 포함).</summary>
    public readonly SortedSet<string> Modules = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>펼치지 못한 안쪽 호출.</summary>
    public readonly SortedSet<string> UnresolvedNames = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<ProcedureFinding> ExecRejects = [];
    public readonly List<ProcedureFinding> ExecWarnings = [];
    /// <summary>이 모듈 자신의 반환 값 판정(ReturnValues.Judge, 2026-11-17). 합치지 않는다.</summary>
    public ReturnJudgement? Return;
    /// <summary>이 모듈이 직접 부르는 프로시저(쓴 이름 그대로) → 펼친 그 프로시저의 반환 값 판정(펼치지 못했으면 null). <c>EXEC @v = 안쪽</c> 판정에 쓴다(합치지 않는다).</summary>
    public readonly Dictionary<string, ReturnJudgement?> CallReturns = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// 펼친(또는 본문만 읽은) 프로시저 결과를 합친다: 쓰기 대상, 비결정 쓰기, 외부 부작용, ROLLBACK, 트랜잭션 제어(+ EXEC 전용 사실).
    /// 동적 SQL·프로시저 호출 이름은 합치지 않는다(트리거 본문 속성이고, 프로시저 쪽 미상은 UnresolvedProcedureCalls로 나타낸다).
    /// </summary>
    /// <summary>
    /// 예상값으로 표시할 (테이블, 열): 비결정 쓰기 가운데 같은 본문(펼친 안쪽 포함)이 예상값이 아닌 값으로도 쓰는 (테이블, 열)을 뺀다.
    /// C11은 이 표시를 (테이블, 열) 단위로 EXEC의 모든 깊이 1 묶음에 붙이므로, 섞여 있으면 <c>SET b = DB_ID()</c> 뒤 <c>SET b = (b - 7) * 1000000</c>도
    /// 대조에서 빠졌다(2026-12-10 보안 점검). 흐름을 보지 않아 결정적 쓰기가 앞에 있어도 지운다(엄격 쪽).
    /// </summary>
    public List<TableColumn> MarkedWrites() =>
        NondeterministicWrites
            .Where(w => !StrictWrites.Any(s => s.Table.Equals(w.Table, StringComparison.OrdinalIgnoreCase) && s.Column.Equals(w.Column, StringComparison.OrdinalIgnoreCase)))
            .OrderBy(w => w.Table, StringComparer.OrdinalIgnoreCase).ThenBy(w => w.Column, StringComparer.OrdinalIgnoreCase).ToList();

    public void Merge(Accumulator p)
    {
        WriteTargets.UnionWith(p.WriteTargets);
        NondeterministicWrites.UnionWith(p.NondeterministicWrites);
        StrictWrites.UnionWith(p.StrictWrites);
        External.UnionWith(p.External);
        Rollback |= p.Rollback;
        TransactionControl |= p.TransactionControl;
        Modules.UnionWith(p.Modules);
        UnresolvedNames.UnionWith(p.UnresolvedNames);
        foreach (var f in p.ExecRejects) if (!ExecRejects.Contains(f)) ExecRejects.Add(f);
        foreach (var f in p.ExecWarnings) if (!ExecWarnings.Contains(f)) ExecWarnings.Add(f);
    }
}

/// <summary>
/// 반환 값 비결정 판정(2026-11-17, PR #11 검토 뒤 좁힘). 대상 프로시저의 값 있는 RETURN을 하나씩 본다.
/// <list type="bullet">
/// <item>정수 리터럴(괄호·부호 포함): LiteralReturnValues에 넣는다. 값 없는 RETURN과 본문 끝은 0이라 0은 늘 넣는다.</item>
/// <item>순수한 원천 식(VariableFlow.IsSource, IDENTITY 함수 포함): 비결정 함수·IDENTITY 함수(SCOPE_IDENTITY·IDENT_CURRENT·@@IDENTITY)·숫자 리터럴·원천 변수를
///   CAST·CONVERT·산술·날짜 내장 함수로만 감싼 식. 하위 쿼리·CASE·COALESCE 등이 섞이면 원천이 아니다(PR #15 검토).</item>
/// <item><c>EXEC @v = 안쪽</c>: 펼친 안쪽 프로시저의 이 판정이 비결정일 때만 @v가 원천이고(식 전체가 그 변수일 때만), 안쪽 리터럴 반환 값을 바깥 집합에 합친다.
///   안쪽을 펼치지 못했으면 원천이 아니다.</item>
/// <item>그 밖(데이터로 정해지는 변수·@@ROWCOUNT·분기 안에서 대입한 변수·정수가 아닌 리터럴 등): 하나라도 있으면 비결정으로 보지 않는다(엄격 비교, 롤백 쪽).</item>
/// </list>
/// 원천 식이 하나 이상이고 나머지가 모두 정수 리터럴이면 비결정이다. [적용]은 리터럴 값은 그대로, 그 밖의 값은 NULL 여부만 대조한다(샌드박스 IDENTITY는 미리보기마다 소비되어 원본과 다르다, A13).
/// </summary>
internal static class ReturnValues
{
    /// <summary>프로시저 본문의 반환 값 판정. calls는 이 본문이 직접 부르는 프로시저(쓴 이름) → 펼친 그 프로시저의 판정(펼치지 못했으면 null).</summary>
    public static ReturnJudgement Judge(ProcedureStatementBody proc, IReadOnlyDictionary<string, ReturnJudgement?> calls)
    {
        var body = proc.StatementList;
        var literals = new SortedSet<int> { 0 };
        ReturnJudgement? Inner(ExecuteSpecification spec) =>
            spec.ExecutableEntity is ExecutableProcedureReference { ProcedureReference.ProcedureReference.Name: { } n }
            && calls.TryGetValue(SqlSyntax.Name(n), out var j) ? j : null;
        var flow = VariableFlow.Analyze(body, identity: true, proc.Parameters.Select(p => p.VariableName.Value), spec =>
        {
            if (Inner(spec) is not { Nondeterministic: true } j) return false;
            literals.UnionWith(j.Literals);   // 안쪽이 리터럴로 돌려준 값은 바깥에서도 그대로 비교한다
            return true;
        });
        var finder = new ReturnFinder();
        body.Accept(finder);
        bool source = false, other = false;
        foreach (var e in finder.Expressions)
        {
            if (IntegerLiteral(e) is { } v) literals.Add(v);
            else if (flow.IsSource(e)) source = true;
            else other = true;
        }
        return new ReturnJudgement(source && !other, literals.ToList());
    }

    /// <summary>정수 리터럴(괄호, 단항 +·-)의 값. int 범위 밖이거나 정수 리터럴이 아니면 null.</summary>
    static int? IntegerLiteral(ScalarExpression e) => e switch
    {
        ParenthesisExpression p => IntegerLiteral(p.Expression),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Positive, Expression: { } inner } => IntegerLiteral(inner),
        UnaryExpression { UnaryExpressionType: UnaryExpressionType.Negative, Expression: { } inner } => IntegerLiteral(inner) is { } x ? -x : null,
        IntegerLiteral i when int.TryParse(i.Value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v) => v,
        _ => null,
    };

    sealed class ReturnFinder : TSqlFragmentVisitor
    {
        public readonly List<ScalarExpression> Expressions = [];
        public override void Visit(ReturnStatement n)
        {
            if (n.Expression is { } e) Expressions.Add(e);
        }
    }
}

/// <summary>반환 값 판정 결과(ReturnValues.Judge): 비결정 여부와 리터럴로 돌려줄 수 있는 값(0 포함, 오름차순).</summary>
internal sealed record ReturnJudgement(bool Nondeterministic, IReadOnlyList<int> Literals);

internal sealed class CtePrepass(Dictionary<string, List<QueryExpression>> defs) : TSqlFragmentVisitor
{
    public override void Visit(CommonTableExpression node)
    {
        if (!defs.TryGetValue(node.ExpressionName.Value, out var list)) defs[node.ExpressionName.Value] = list = [];
        list.Add(node.QueryExpression);
    }
}

internal sealed class NamedReferenceCollector : TSqlFragmentVisitor
{
    public readonly List<NamedTableReference> Refs = [];
    public override void Visit(NamedTableReference n) => Refs.Add(n);
}

/// <summary>쓰기 대상·외부 부작용·트랜잭션 제어·프로시저 호출을 모은다(트리거 본문과 프로시저 본문 공통).</summary>
internal sealed class BodyVisitor(Accumulator a, VariableFlow? variables = null) : TSqlFragmentVisitor
{
    /// <summary>동적 SQL 진입점(이름 그대로 실행할 문자열·핸들을 받는 시스템 프로시저).</summary>
    static readonly HashSet<string> DynamicEntryPoints = new(
        ["sp_executesql", "sp_prepare", "sp_prepexec", "sp_prepexecrpc", "sp_execute", "sp_unprepare",
         "sp_cursoropen", "sp_cursorprepare", "sp_cursorprepexec", "sp_cursorexecute"],
        StringComparer.OrdinalIgnoreCase);

    public override void Visit(InsertSpecification n) => Write(n, n.Target, null);
    public override void Visit(UpdateSpecification n) => Write(n, n.Target, n.FromClause);
    public override void Visit(DeleteSpecification n) => Write(n, n.Target, n.FromClause);
    public override void Visit(MergeSpecification n) => Write(n, n.Target, null);
    public override void Visit(RollbackTransactionStatement n) => a.Rollback = true;
    public override void Visit(CommitTransactionStatement n) => a.TransactionControl = true;
    public override void Visit(BeginTransactionStatement n) => a.TransactionControl = true;
    public override void Visit(SaveTransactionStatement n) => a.TransactionControl = true;
    public override void Visit(OpenQueryTableReference n) => a.External.Add("OPENQUERY");
    public override void Visit(OpenRowsetTableReference n) => a.External.Add("OPENROWSET");
    public override void Visit(AdHocTableReference n) => a.External.Add("OPENDATASOURCE");
    public override void Visit(BulkOpenRowset n) => a.External.Add("OPENROWSET");
    public override void Visit(BulkInsertStatement n) => a.External.Add("BULK_INSERT");

    // (b) Service Broker: 큐·대화는 트랜잭션 밖 상태와 엮이고 원본 서비스로 메시지를 보낼 수 있다.
    public override void Visit(BeginDialogStatement n) => a.External.Add("service-broker:BEGIN_DIALOG");
    public override void Visit(BeginConversationTimerStatement n) => a.External.Add("service-broker:BEGIN_CONVERSATION_TIMER");
    public override void Visit(SendStatement n) => a.External.Add("service-broker:SEND");
    public override void Visit(ReceiveStatement n) => a.External.Add("service-broker:RECEIVE");
    public override void Visit(EndConversationStatement n) => a.External.Add("service-broker:END_CONVERSATION");
    public override void Visit(GetConversationGroupStatement n) => a.External.Add("service-broker:GET_CONVERSATION_GROUP");
    public override void Visit(MoveConversationStatement n) => a.External.Add("service-broker:MOVE_CONVERSATION");

    public override void Visit(NamedTableReference n) => ExternalName(n.SchemaObject);
    public override void Visit(SchemaObjectFunctionTableReference n) => ExternalName(n.SchemaObject);

    /// <summary>4부분(링크드 서버), msdb, (a) 그 밖의 다른 DB 3부분 이름(tempdb 제외)을 외부 부작용으로 표시한다.</summary>
    void ExternalName(SchemaObjectName s)
    {
        if (s.ServerIdentifier != null) { a.External.Add("4-part:" + SqlSyntax.Name(s)); return; }
        var db = s.DatabaseIdentifier?.Value;
        if (db is null || db.Equals("tempdb", StringComparison.OrdinalIgnoreCase)) return;
        a.External.Add((db.Equals("msdb", StringComparison.OrdinalIgnoreCase) ? "msdb:" : "3-part:") + SqlSyntax.Name(s));
    }

    public override void Visit(ExecuteSpecification n)
    {
        if (n.LinkedServer != null) a.External.Add("linked-server:" + n.LinkedServer.Value);
        switch (n.ExecutableEntity)
        {
            case ExecutableStringList:
                a.DynamicSql = true;
                break;
            case ExecutableProcedureReference pr:
                var pn = pr.ProcedureReference.ProcedureReference?.Name;
                if (pn == null) { a.DynamicSql = true; break; } // EXEC @procvar
                var last = pn.BaseIdentifier.Value;
                if (DynamicEntryPoints.Contains(last)) { a.DynamicSql = true; break; }
                var name = SqlSyntax.Name(pn);
                a.ProcedureCalls.Add(name);
                a.Calls.Add((name, pn));
                ExternalName(pn);
                if (last.StartsWith("xp_", StringComparison.OrdinalIgnoreCase)) a.External.Add("xp_:" + name);
                else if (last.StartsWith("sp_OA", StringComparison.OrdinalIgnoreCase)) a.External.Add("sp_oa:" + name);
                else if (IsSystemLike(pn) && a.Procedures.Find(pn, a.TriggerSchema) is null)
                    a.External.Add("system-proc:" + name); // (c) 허용 목록 방식: 카탈로그 사용자 프로시저가 아닌 시스템 프로시저는 부작용을 모른다
                break;
        }
    }

    static bool IsSystemLike(SchemaObjectName n) =>
        n.BaseIdentifier.Value.StartsWith("sp_", StringComparison.OrdinalIgnoreCase)
        || string.Equals(n.SchemaIdentifier?.Value, "sys", StringComparison.OrdinalIgnoreCase)
        || string.Equals(n.DatabaseIdentifier?.Value, "master", StringComparison.OrdinalIgnoreCase);

    void Write(TSqlFragment spec, TableReference? target, FromClause? from)
    {
        if (target is not NamedTableReference nt) return; // 변수(@t)·기타
        var resolved = SqlSyntax.ResolveAlias(nt, from);
        var tables = AddTarget(resolved, [], out var catalogTable);
        if (spec is InsertSpecification or UpdateSpecification or MergeSpecification && tables.Count > 0)
        {
            // 비결정 값이 정해지는 (테이블, 열): 대상이 하나로 정해질 때만(CTE로 여러 개 후보면 열 귀속을 알 수 없다)
            if (tables.Count == 1)
            {
                var display = tables[0];
                var ct = catalogTable ?? FindTable(display);
                var known = ct is null ? null : a.Catalog.Columns.Where(c => c.ObjectId == ct.ObjectId).Select(c => c.Name).ToList();
                var marked = SqlSyntax.NondeterministicColumns(spec, () => SqlSyntax.InsertableColumns(a.Catalog, ct), variables);
                foreach (var col in marked)
                    a.NondeterministicWrites.Add(new TableColumn { Table = display, Column = known?.FirstOrDefault(k => k.Equals(col, StringComparison.OrdinalIgnoreCase)) ?? col });
                foreach (var col in SqlSyntax.StrictlyAssignedColumns(spec, () => SqlSyntax.InsertableColumns(a.Catalog, ct), marked))
                    a.StrictWrites.Add(new TableColumn { Table = display, Column = known?.FirstOrDefault(k => k.Equals(col, StringComparison.OrdinalIgnoreCase)) ?? col });
            }
        }
    }

    CatalogTable? FindTable(string display)
    {
        var i = display.IndexOf('.');
        return i < 0 ? null : a.Resolver.Find(display[..i], display[(i + 1)..]);
    }

    /// <summary>쓰기 대상 하나를 해석해 WriteTargets에 넣고, 넣은 이름들을 돌려준다(CTE면 정의 안의 기반 테이블들).</summary>
    List<string> AddTarget(NamedTableReference nt, HashSet<string> visitedCtes, out CatalogTable? catalogTable)
    {
        catalogTable = null;
        var so = nt.SchemaObject;
        var baseName = so.BaseIdentifier.Value;
        if (baseName.StartsWith('#') || baseName.StartsWith('@')) return [];
        if (so.SchemaIdentifier == null && so.DatabaseIdentifier == null)
        {
            if (baseName.Equals("inserted", StringComparison.OrdinalIgnoreCase) || baseName.Equals("deleted", StringComparison.OrdinalIgnoreCase)) return [];
            if (a.CteDefinitions.TryGetValue(baseName, out var defs))
            {
                var added = new List<string>();
                if (!visitedCtes.Add(baseName)) return added;
                foreach (var def in defs)
                {
                    var refs = new NamedReferenceCollector();
                    def.Accept(refs);
                    foreach (var r in refs.Refs)
                        foreach (var name in AddTarget(r, visitedCtes, out _)) if (!added.Contains(name)) added.Add(name);
                }
                return added;
            }
        }
        var (display, table) = a.Resolver.Resolve(so, a.TriggerSchema, "dbo");
        catalogTable = table;
        a.WriteTargets.Add(display);
        return [display];
    }
}

/// <summary>
/// 트랜잭션 구조 검사(검토 2026-11-13). COMMIT은 그 지점에서 "확실히 열린" BEGIN TRAN이 있어야 한다:
/// 같은 블록이나 감싼 블록에서 앞서 실행된 BEGIN만 센다. IF/ELSE는 두 갈래 중 작은 쪽, WHILE 본문 안 BEGIN은 밖에서 세지 않고
/// 본문이 열린 수를 줄이면(반복하면 도구 트랜잭션에 닿음) 거부, CATCH는 TRY 앞과 TRY 안 모든 지점 중 가장 작은 값에서 시작, ROLLBACK은 0, RETURN·THROW 뒤는 도달 불가.
/// CATCH 안 "IF XACT_STATE() = 1 COMMIT"처럼 TRY 안에서 연 트랜잭션을 CATCH에서 확정하는 모양도 거부된다(닫힌 쪽, SP16 뒤 재검토).
/// </summary>
internal static class TranFlow
{
    /// <summary>End = 끝에서 확실히 열린 수(null = 도달 불가), Min = 지나온 모든 지점의 가장 작은 값.</summary>
    readonly record struct Flow(int? End, int Min);

    public static List<string> Check(StatementList body)
    {
        var problems = new List<string>();
        Seq(body.Statements, 0, problems);
        return problems;
    }

    static int? MinOrNull(int? a, int? b) => a is null ? b : b is null ? a : Math.Min(a.Value, b.Value);

    static Flow Seq(IEnumerable<TSqlStatement> statements, int? d, List<string> p)
    {
        var min = d ?? int.MaxValue;
        foreach (var s in statements)
        {
            if (d is not int cur) break;
            var f = One(s, cur, p);
            min = Math.Min(min, f.Min);
            d = f.End;
        }
        return new(d, min);
    }

    static Flow One(TSqlStatement s, int d, List<string> p)
    {
        switch (s)
        {
            case BeginTransactionStatement:
                return new(d + 1, d);
            case CommitTransactionStatement:
                if (d > 0) return new(d - 1, d - 1);
                p.Add("COMMIT 앞에 확실히 열린 BEGIN TRAN이 없음(분기·반복·TRY 안에서만 열렸거나 이미 닫힘)");
                return new(0, 0);
            case RollbackTransactionStatement { Name: null }:
                return new(0, 0);
            case ReturnStatement or ThrowStatement:
                return new(null, d);
            case BeginEndBlockStatement b:
                return Seq(b.StatementList.Statements, d, p);
            case IfStatement i:
                var then = One(i.ThenStatement, d, p);
                var other = i.ElseStatement is null ? new Flow(d, d) : One(i.ElseStatement, d, p);
                return new(MinOrNull(then.End, other.End), Math.Min(then.Min, other.Min));
            case WhileStatement w:
                var body = One(w.Statement, d, p);
                if (body.End is int end && end < d) p.Add("반복문 본문의 COMMIT이 열린 트랜잭션 수를 줄임(반복하면 도구 트랜잭션에 닿음)");
                var low = Math.Min(d, body.Min); // BREAK 지점 포함
                return new(low, low);
            case TryCatchStatement tc:
                var tr = Seq(tc.TryStatements.Statements, d, p);
                var ca = Seq(tc.CatchStatements.Statements, Math.Min(d, tr.Min), p);
                return new(MinOrNull(tr.End, ca.End), Math.Min(tr.Min, ca.Min));
            default:
                return new(d, d);
        }
    }
}

/// <summary>
/// EXEC 미리보기 본문 규칙(프로시저 모듈 하나). 허용 목록 방식: 아는 문장만 통과시키고 나머지는 거부 사실로 남긴다.
/// "성공 경로"는 CATCH 블록 밖 전부로 본다(SP16 전까지 닫힌 쪽: TRY 밖의 @@TRANCOUNT 분기도 도구 트랜잭션 때문에 원본과 갈린다).
/// </summary>
internal sealed class ExecRulesVisitor(Accumulator a, string module, FunctionGate functions) : TSqlFragmentVisitor
{
    int catchDepth;
    int begins;
    int commits;
    int gotos;

    static readonly HashSet<string> Allowed =
    [
        "InsertStatement", "UpdateStatement", "DeleteStatement", "MergeStatement", "SelectStatement",
        "DeclareVariableStatement", "DeclareTableVariableStatement", "SetVariableStatement", "IfStatement", "WhileStatement",
        "BeginEndBlockStatement", "TryCatchStatement", "ReturnStatement", "GoToStatement", "LabelStatement", "BreakStatement",
        "ContinueStatement", "ThrowStatement", "RaiseErrorStatement", "PrintStatement", "ExecuteStatement",
        "BeginTransactionStatement", "CommitTransactionStatement", "RollbackTransactionStatement", "SaveTransactionStatement",
        "PredicateSetStatement", "SetTransactionIsolationLevelStatement", "SetIdentityInsertStatement", "SetRowCountStatement",
        "DeclareCursorStatement", "OpenCursorStatement", "FetchCursorStatement", "CloseCursorStatement", "DeallocateCursorStatement",
        // Service Broker는 BodyVisitor가 외부 부작용으로 표시한다(여기서 또 거부하지 않는다).
        "BeginDialogStatement", "BeginConversationTimerStatement", "SendStatement", "ReceiveStatement", "EndConversationStatement",
        "GetConversationGroupStatement", "MoveConversationStatement",
    ];

    void Reject(string rule, string detail) => a.ExecRejects.Add(new(rule, $"{module}: {detail}"));
    void Warn(string rule, string detail) => a.ExecWarnings.Add(new(rule, $"{module}: {detail}"));

    /// <summary>모듈 하나를 다 본 뒤 트랜잭션 구조를 판정한다(<see cref="TranFlow"/>, 검토 2026-11-13: 개수 비교는 분기·반복·GOTO로 우회됐다).</summary>
    public void Finish(StatementList body)
    {
        var problems = TranFlow.Check(body);
        if (gotos > 0 && commits > 0) problems.Add("GOTO가 있는 모듈의 COMMIT(흐름을 정적으로 따라갈 수 없음)");
        foreach (var p in problems.Distinct()) Reject(AnalysisRules.RejectProcUnbalancedCommit, p);
        if (problems.Count == 0 && begins > 0) Warn(AnalysisRules.WarnProcNestedTransaction, $"BEGIN TRAN {begins}개·COMMIT {commits}개(도구 트랜잭션 안의 중첩 트랜잭션)");
    }

    public override void Visit(GoToStatement node) => gotos++;

    // E11: 샌드박스의 감사 트리거 때문에 원본과 달리 실패한다(트리거가 있는 테이블의 INTO 없는 OUTPUT, 트리거가 있는 테이블로의 OUTPUT INTO).
    public override void Visit(OutputClause node) =>
        Reject(AnalysisRules.RejectProcStatementNotAllowed, "OUTPUT 절(INTO 없이 결과를 냄): 샌드박스 감사 트리거 때문에 원본과 달리 실패할 수 있음(E11)");

    public override void Visit(OutputIntoClause node)
    {
        if (node.IntoTable is NamedTableReference nt && !nt.SchemaObject.BaseIdentifier.Value.StartsWith('#'))
            Reject(AnalysisRules.RejectProcStatementNotAllowed, $"OUTPUT ... INTO 실제 테이블 {SqlSyntax.Name(nt.SchemaObject)}: 샌드박스 감사 트리거 때문에 원본과 달리 실패할 수 있음(E11)");
    }

    // 사용자 정의 함수는 프로시저 소유권 체인으로 실행된다. 카탈로그 함수 정보로 판정해(FunctionGate) 안전하다고 볼 수 없으면 거부한다(2026-11-13).
    public override void Visit(SchemaObjectFunctionTableReference node)
    {
        var so = node.SchemaObject;
        if (string.Equals(so.SchemaIdentifier?.Value, "sys", StringComparison.OrdinalIgnoreCase)) return;
        // 다른 DB·서버 함수는 판정할 수 없다. BodyVisitor는 tempdb를 외부로 보지 않으므로 여기서 직접 거부한다(검토 2026-11-13).
        if (so.DatabaseIdentifier != null || so.ServerIdentifier != null)
        {
            Reject(AnalysisRules.RejectProcUnresolvedCall, $"사용자 정의 함수 {SqlSyntax.Name(so)}(다른 DB 함수라 판정할 수 없음)");
            return;
        }
        if (functions.Check(so.SchemaIdentifier?.Value, so.BaseIdentifier.Value, a.TriggerSchema) is { } why)
            Reject(AnalysisRules.RejectProcUnresolvedCall, $"사용자 정의 함수 {SqlSyntax.Name(so)}({why})");
    }

    public override void ExplicitVisit(TryCatchStatement node)
    {
        node.TryStatements?.Accept(this);
        catchDepth++;
        node.CatchStatements?.Accept(this);
        catchDepth--;
        var raises = new RaiseFinder();
        node.CatchStatements?.Accept(raises);
        if (!raises.Found) Warn(AnalysisRules.WarnProcCatchSwallows, "CATCH가 THROW·RAISERROR 없이 오류를 삼킴");
    }

    public override void Visit(TSqlStatement node)
    {
        var type = node.GetType().Name;
        if (Allowed.Contains(type)) return;
        switch (node)
        {
            case CreateTableStatement c when c.SchemaObjectName.BaseIdentifier.Value.StartsWith('#'):
                Warn(AnalysisRules.WarnProcTempTable, "#임시 테이블 " + c.SchemaObjectName.BaseIdentifier.Value);
                return;
            case DropTableStatement d when d.Objects.All(o => o.BaseIdentifier.Value.StartsWith('#')):
                return;
            case CreateIndexStatement ci when ci.OnName.BaseIdentifier.Value.StartsWith('#'):
                return;
            case TruncateTableStatement:
                Reject(AnalysisRules.RejectProcStatementNotAllowed, "TRUNCATE(DELETE 트리거가 발동하지 않음)");
                return;
        }
        if (type.StartsWith("Create", StringComparison.Ordinal) || type.StartsWith("Alter", StringComparison.Ordinal) || type.StartsWith("Drop", StringComparison.Ordinal))
            Reject(AnalysisRules.RejectProcDdl, type.Replace("Statement", ""));
        else
            Reject(AnalysisRules.RejectProcStatementNotAllowed, type.Replace("Statement", ""));
    }

    public override void Visit(BeginTransactionStatement node)
    {
        begins++;
        if (node.Distributed) Reject(AnalysisRules.RejectProcStatementNotAllowed, "BEGIN DISTRIBUTED TRANSACTION");
    }

    public override void Visit(CommitTransactionStatement node) => commits++;
    public override void Visit(SaveTransactionStatement node) => Reject(AnalysisRules.RejectProcSavepoint, "SAVE TRANSACTION");

    public override void Visit(RollbackTransactionStatement node)
    {
        if (node.Name is not null) Reject(AnalysisRules.RejectProcSavepoint, "저장점으로 ROLLBACK");
        else Warn(AnalysisRules.WarnProcRollback, catchDepth > 0 ? "CATCH 안 ROLLBACK" : "ROLLBACK");
    }

    public override void Visit(GlobalVariableExpression node)
    {
        if (node.Name.Equals("@@TRANCOUNT", StringComparison.OrdinalIgnoreCase)) TranState("@@TRANCOUNT");
    }

    public override void Visit(FunctionCall node)
    {
        if (node.CallTarget is null && node.FunctionName.Value.Equals("XACT_STATE", StringComparison.OrdinalIgnoreCase)) TranState("XACT_STATE()");
        if (UnjudgeableCallTarget(node) is { } unjudgeable) { Reject(AnalysisRules.RejectProcUnresolvedCall, unjudgeable); return; }
        // 스키마로 한정한 호출 = 사용자 정의 스칼라 함수·집계. 두 부분 이상(다른 DB 함수, 열의 xml·CLR 형식 메서드)은 판정할 수 없어 거부한다(닫힌 쪽).
        if (node.CallTarget is MultiPartIdentifierCallTarget t)
        {
            var ids = t.MultiPartIdentifier.Identifiers;
            var display = string.Join('.', ids.Select(i => i.Value)) + "." + node.FunctionName.Value;
            var why = ids.Count == 1 ? functions.Check(ids[0].Value, node.FunctionName.Value, a.TriggerSchema) : "다른 DB 함수이거나 열 메서드라 판정할 수 없음";
            if (why is not null) Reject(AnalysisRules.RejectProcUnresolvedCall, $"사용자 정의 함수 {display}({why})");
        }
    }

    public override void Visit(UserDefinedTypePropertyAccess node) => Reject(AnalysisRules.RejectProcUnresolvedCall, UdtPropertyReason);

    // 프로시저 본문이 읽는 뷰 안의 함수·외부 참조도 판정한다(2026-11-13). 뷰에 쓰는 것은 따로 REJECT_PROC_WRITE_TARGET이다.
    public override void Visit(NamedTableReference node)
    {
        // 동의어·tempdb 영구 개체·테이블 계산 열/제약 함수·뷰 본문(2026-11-13). CTE 이름은 건너뛴다.
        if (functions.CheckNameReference(node.SchemaObject, a.TriggerSchema, a.CteDefinitions) is { } why)
            Reject(AnalysisRules.RejectProcUnresolvedCall, why);
    }

    internal const string UdtPropertyReason = "사용자 정의 형식 속성 접근(CLR 형식이면 코드가 실행됨, 판정할 수 없음)";
    static readonly HashSet<string> XmlMethods = new(["value", "query", "exist", "nodes", "modify"], StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// CLR 사용자 형식의 정적 메서드(<c>dbo.T::M()</c>)와, 변수·식의 메서드(<c>@x.M()</c>) 가운데 xml 메서드가 아닌 것은 판정할 수 없다(검토 2026-11-13, 닫힌 쪽:
    /// 공간·hierarchyid 형식 메서드도 여기서 거부된다). 거부 이유, 판정할 수 있으면 null.
    /// </summary>
    internal static string? UnjudgeableCallTarget(FunctionCall node) => node.CallTarget switch
    {
        UserDefinedTypeCallTarget u => $"사용자 정의 형식 메서드 {SqlSyntax.Name(u.SchemaObjectName)}::{node.FunctionName.Value}(CLR 코드가 실행됨, 판정할 수 없음)",
        ExpressionCallTarget when !XmlMethods.Contains(node.FunctionName.Value) => $"식의 메서드 호출 .{node.FunctionName.Value}()(CLR 형식 메서드일 수 있어 판정할 수 없음)",
        _ => null,
    };

    // 도구 트랜잭션 안이라 성공 경로의 @@TRANCOUNT·XACT_STATE() 값은 원본과 다르다(SP16 뒤 재검토).
    void TranState(string what)
    {
        if (catchDepth > 0) Warn(AnalysisRules.WarnProcXactStateCheck, $"CATCH 안 {what} 검사");
        else Reject(AnalysisRules.RejectProcTrancountBranch, $"CATCH 밖에서 {what}를 읽음");
    }

    public override void Visit(RaiseErrorStatement node)
    {
        if ((node.RaiseErrorOptions & RaiseErrorOptions.Log) != 0) Reject(AnalysisRules.RejectProcExternalEffect, "RAISERROR ... WITH LOG(오류 로그에 씀)");
    }

    public override void Visit(CursorDefinition node) => Warn(AnalysisRules.WarnProcCursor, "커서");
    public override void Visit(DeclareTableVariableStatement node) => Warn(AnalysisRules.WarnProcTableVariable, "테이블 변수 " + node.Body.VariableName.Value);

    public override void Visit(SelectStatement node)
    {
        if (node.Into is { } into)
        {
            if (into.BaseIdentifier.Value.StartsWith('#')) Warn(AnalysisRules.WarnProcTempTable, "SELECT ... INTO " + into.BaseIdentifier.Value);
            else Reject(AnalysisRules.RejectProcDdl, "SELECT ... INTO " + SqlSyntax.Name(into));
            return;
        }
        var assignsOnly = SqlSyntax.QuerySpecifications(node.QueryExpression).All(q => q.SelectElements.All(e => e is SelectSetVariable));
        if (!assignsOnly) Warn(AnalysisRules.WarnProcResultSet, "결과 집합을 내는 SELECT");
    }

    sealed class RaiseFinder : TSqlFragmentVisitor
    {
        public bool Found;
        public override void Visit(ThrowStatement node) => Found = true;
        public override void Visit(RaiseErrorStatement node) => Found = true;
    }
}
