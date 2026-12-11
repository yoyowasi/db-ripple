using System.Text;

namespace DbRipple.Postgres;

/// <summary>문장 한 개(원문 위치 포함).</summary>
public sealed record PgStatementText(string Sql, int Start, int End, string Cleaned);

/// <summary>낱말(식별자·키워드·인용 식별자)과 원문 위치.</summary>
public sealed record PgToken(string Text, bool Quoted, int Start, int End)
{
    /// <summary>키워드 비교용 대문자(인용 식별자는 그대로).</summary>
    public string Upper => Quoted ? Text : Text.ToUpperInvariant();
}

/// <summary>
/// PostgreSQL SQL 문장 나누기(설계 결정 6). 세미콜론으로 나누되 '…'(E'…' 포함), "…", $태그$…$태그$, -- 주석, 중첩 /* */ 주석 안은 건너뛴다.
/// 완전한 파서가 아니며, 허용 판단은 첫 낱말과 대상 테이블만 본다. 끝나지 않은 인용·주석은 오류로 돌려준다.
/// </summary>
public static class PgSqlLexer
{
    /// <summary>문장들로 나눈다. Cleaned는 주석을 공백으로, 문자열·달러 인용 안쪽을 공백으로 바꾼 같은 길이 문자열(위치가 원문과 같다).</summary>
    public static (IReadOnlyList<PgStatementText> Statements, string? Error, int ErrorAt) Split(string sql)
    {
        var cleaned = new StringBuilder(sql.Length);
        var result = new List<PgStatementText>();
        var start = 0;
        var i = 0;
        while (i < sql.Length)
        {
            var c = sql[i];
            if (c == '-' && Peek(sql, i + 1) == '-')
            {
                // PostgreSQL(scan.l newline [\n\r])과 Npgsql은 줄 주석을 \r에서도 끝낸다. \n만 보면 "--\r; COMMIT; …"의 뒤 문장이 주석으로 가려져
                // 거부 검사를 건너뛴 채 실행된다(2026-12-10 보안 점검).
                var s = i;
                while (i < sql.Length && sql[i] != '\n' && sql[i] != '\r') i++;
                cleaned.Append(' ', i - s);
                continue;
            }
            if (c == '/' && Peek(sql, i + 1) == '*')
            {
                var s = i;
                var depth = 1;
                i += 2;
                while (i < sql.Length && depth > 0)
                {
                    if (sql[i] == '/' && Peek(sql, i + 1) == '*') { depth++; i += 2; }
                    else if (sql[i] == '*' && Peek(sql, i + 1) == '/') { depth--; i += 2; }
                    else i++;
                }
                if (depth > 0) return ([], "닫히지 않은 /* 주석", s);
                AppendBlank(cleaned, sql, s, i);
                continue;
            }
            if (c == '\'')
            {
                var s = i;
                var backslash = s > 0 && (sql[s - 1] is 'E' or 'e') && (s < 2 || !IsIdentChar(sql[s - 2]));
                i++;
                var closed = false;
                while (i < sql.Length)
                {
                    if (backslash && sql[i] == '\\') { i += 2; continue; }
                    if (sql[i] == '\'')
                    {
                        if (Peek(sql, i + 1) == '\'') { i += 2; continue; }
                        i++;
                        closed = true;
                        break;
                    }
                    i++;
                }
                if (!closed) return ([], "닫히지 않은 문자열(')", s);
                // 서버는 줄바꿈을 사이에 둔 '…' 조각을 앞 문자열의 이어 쓰기로 읽고 E 모드도 이어 간다(scan.l quotecontinue). 렉서가 새 일반 문자열로 보면
                // E'x'⏎'\' ' …에서 따옴표 경계가 어긋나 서버가 실행하는 부분을 문자열로 지운다(2026-12-10 2차 검토). 드문 형태라 받지 않는다(닫힌 쪽).
                if (backslash && QuoteContinuation(sql, i) >= 0) return ([], "E 문자열 이어 쓰기(줄바꿈 뒤 '…')는 받지 않습니다", s);
                cleaned.Append('\'');
                AppendBlank(cleaned, sql, s + 1, i - 1);
                cleaned.Append('\'');
                continue;
            }
            if (c == '"')
            {
                var s = i;
                i++;
                var closed = false;
                while (i < sql.Length)
                {
                    if (sql[i] == '"')
                    {
                        if (Peek(sql, i + 1) == '"') { i += 2; continue; }
                        i++;
                        closed = true;
                        break;
                    }
                    i++;
                }
                if (!closed) return ([], "닫히지 않은 인용 식별자(\")", s);
                cleaned.Append(sql, s, i - s); // 인용 식별자는 낱말이므로 그대로 둔다
                continue;
            }
            if (c == '$' && (i == 0 || !IsIdentChar(sql[i - 1])) && DollarTag(sql, i) is { } tag)
            {
                var s = i;
                var close = sql.IndexOf(tag, i + tag.Length, StringComparison.Ordinal);
                if (close < 0) return ([], "닫히지 않은 달러 인용(" + tag + ")", s);
                i = close + tag.Length;
                cleaned.Append('\'');
                AppendBlank(cleaned, sql, s + 1, i - 1);
                cleaned.Append('\'');
                continue;
            }
            if (c == ';')
            {
                Add(result, sql, cleaned.ToString(), start, i);
                cleaned.Append(' ');
                i++;
                start = i;
                continue;
            }
            cleaned.Append(c);
            i++;
        }
        Add(result, sql, cleaned.ToString(), start, sql.Length);
        return (result, null, -1);
    }

    /// <summary>문장의 낱말들(Cleaned 기준, 숫자·연산자는 건너뜀).</summary>
    public static IReadOnlyList<PgToken> Tokens(PgStatementText st, int max = int.MaxValue)
    {
        var list = new List<PgToken>();
        var s = st.Cleaned;
        var i = 0;
        while (i < s.Length && list.Count < max)
        {
            var c = s[i];
            if (c == '"')
            {
                var b = i;
                i++;
                var sb = new StringBuilder();
                while (i < s.Length)
                {
                    if (s[i] == '"' && i + 1 < s.Length && s[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                    if (s[i] == '"') { i++; break; }
                    sb.Append(s[i++]);
                }
                list.Add(new PgToken(sb.ToString(), true, st.Start + b, st.Start + i));
            }
            else if (IsIdentStart(c))
            {
                var b = i;
                while (i < s.Length && IsIdentChar(s[i])) i++;
                list.Add(new PgToken(s[b..i], false, st.Start + b, st.Start + i));
            }
            else if (c == '.')
            {
                list.Add(new PgToken(".", false, st.Start + i, st.Start + i + 1));
                i++;
            }
            else if (c == '(')
            {
                list.Add(new PgToken("(", false, st.Start + i, st.Start + i + 1));
                i++;
            }
            else i++;
        }
        return list;
    }

    /// <summary>원문 위치 → (줄, 열), 1부터.</summary>
    public static (int Line, int Column) Position(string sql, int offset)
    {
        int line = 1, col = 1;
        for (var k = 0; k < offset && k < sql.Length; k++)
        {
            if (sql[k] == '\n') { line++; col = 1; }
            else col++;
        }
        return (line, col);
    }

    static void Add(List<PgStatementText> result, string sql, string cleaned, int start, int end)
    {
        // 앞뒤 공백·주석만 있는 조각은 문장이 아니다.
        var cs = start;
        var ce = end;
        while (cs < ce && char.IsWhiteSpace(cleaned[cs])) cs++;
        while (ce > cs && char.IsWhiteSpace(cleaned[ce - 1])) ce--;
        if (cs >= ce) return;
        result.Add(new PgStatementText(sql[cs..ce], cs, ce, cleaned[cs..ce]));
    }

    static void AppendBlank(StringBuilder sb, string sql, int from, int to)
    {
        for (var k = from; k < to; k++) sb.Append(sql[k] == '\n' ? '\n' : ' ');
    }

    static char Peek(string s, int i) => i < s.Length ? s[i] : '\0';

    /// <summary>
    /// 닫는 따옴표 바로 뒤 i부터 문자열 이어 쓰기(scan.l quotecontinue: 가로 공백·줄 주석* → 줄바꿈 → (공백 | 줄 주석+줄바꿈)* → ')면
    /// 이어지는 따옴표 위치, 아니면 -1. 블록 주석은 이어 쓰기를 끊는다(서버와 같음).
    /// </summary>
    internal static int QuoteContinuation(string s, int i)
    {
        static int SkipLineComment(string s, int j)
        {
            while (j < s.Length && s[j] != '\n' && s[j] != '\r') j++;
            return j;
        }
        var j = i;
        while (j < s.Length)
        {
            if (s[j] is ' ' or '\t' or '\f') j++;
            else if (s[j] == '-' && Peek(s, j + 1) == '-') j = SkipLineComment(s, j);
            else break;
        }
        if (j >= s.Length || s[j] is not ('\n' or '\r')) return -1;
        j++;
        while (j < s.Length)
        {
            if (s[j] is ' ' or '\t' or '\n' or '\r' or '\f' or '\v') j++;
            else if (s[j] == '-' && Peek(s, j + 1) == '-')
            {
                j = SkipLineComment(s, j);
                if (j >= s.Length) return -1;   // 줄 주석 뒤에는 줄바꿈이 있어야 한다
            }
            else break;
        }
        return j < s.Length && s[j] == '\'' ? j : -1;
    }

    // 글자 분류는 PostgreSQL scan.l과 같게 둔다(2026-12-10 보안 점검): ASCII 밖 글자(UTF-8 \200-\377)는 모두 식별자·달러 태그 글자다.
    // char.IsLetterOrDigit로 보면 "t€$$"·"$€$"를 서버와 다르게 읽어, 서버가 실행하는 부분을 렉서가 문자열로 지워 거부 검사를 건너뛰었다.

    /// <summary>식별자 첫 글자(scan.l ident_start: A-Z a-z _ \200-\377).</summary>
    internal static bool IsIdentStart(char c) => c is >= 'A' and <= 'Z' or >= 'a' and <= 'z' or '_' or >= '\u0080';

    /// <summary>식별자 뒤 글자(scan.l ident_cont: ident_start, 0-9, $).</summary>
    internal static bool IsIdentChar(char c) => IsIdentStart(c) || c is >= '0' and <= '9' or '$';

    /// <summary>$태그$(태그는 비어도 됨)면 그 태그 문자열, 아니면 null(예 $1 매개변수). 태그 글자는 scan.l dolq_start·dolq_cont(식별자 글자에서 $ 뺌).</summary>
    static string? DollarTag(string s, int i)
    {
        var j = i + 1;
        while (j < s.Length && (IsIdentStart(s[j]) || s[j] is >= '0' and <= '9')) j++;
        if (j >= s.Length || s[j] != '$') return null;
        var tag = s[i..(j + 1)];
        return tag.Length > 2 && tag[1] is >= '0' and <= '9' ? null : tag;
    }
}
