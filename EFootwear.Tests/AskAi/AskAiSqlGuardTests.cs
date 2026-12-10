using EFootwear.BLL.AskAi.Services;

namespace EFootwear.Tests.AskAi;

public class AskAiSqlGuardTests
{
    [Theory]
    [InlineData("select product_name, sum(quantity) from sale_lines where status = 'POSTED' group by product_name order by 2 desc limit 5")]
    [InlineData("WITH t AS (SELECT store_name, sum(net_rs) AS total FROM sales GROUP BY store_name) SELECT * FROM t;")]
    [InlineData("select date_trunc('month', sale_date) as month, round(avg(net_rs)) from sales group by 1")]
    [InlineData("select name from products where name = 'Delete; drop table x' -- a comment with ; delete")]
    [InlineData("select count(*) filter (where type = 'RETURN') over (partition by store_name) from sales")]
    public void A_single_read_query_is_allowed_and_gets_a_row_limit(string sql)
    {
        var result = AskAiSqlGuard.Check(sql);

        Assert.True(result.IsAllowed, result.RefusalReason);
        Assert.StartsWith("select * from (", result.SqlToRun);
        Assert.EndsWith("limit 501", result.SqlToRun);
    }

    [Theory]
    [InlineData("delete from sales", "Only a SELECT")]
    [InlineData("select 1; delete from sales", "one statement")]
    [InlineData("with gone as (delete from sales returning *) select * from gone", "\"DELETE\" is not allowed")]
    [InlineData("select * into copy_of_sales from sales", "\"INTO\" is not allowed")]
    [InlineData("select * from pg_catalog.pg_roles", "pg_catalog")]
    [InlineData("select * from \"pg_class\"", "pg_class")]
    [InlineData("select * from information_schema.tables", "information_schema")]
    [InlineData("select set_config('app.company_id', '00000000-0000-0000-0000-000000000000', true)", "set_config")]
    [InlineData("select current_setting('app.company_id')", "current_setting")]
    [InlineData("select pg_sleep(10)", "pg_sleep")]
    [InlineData("select dblink('x', 'y')", "dblink")]
    [InlineData("select lo_import('/etc/passwd')", "lo_import")]
    [InlineData("select core.store_allowed(id) from stores", "without a schema name")]
    [InlineData("select format('%s', name) from stores", "format() is not allowed")]
    [InlineData("select * from sales for update", "\"UPDATE\" is not allowed")]
    public void Anything_but_one_plain_read_is_refused_with_a_reason(string sql, string expectedReason)
    {
        var result = AskAiSqlGuard.Check(sql);

        Assert.False(result.IsAllowed);
        Assert.Contains(expectedReason, result.RefusalReason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Text_inside_quotes_and_comments_is_not_mistaken_for_sql()
    {
        Assert.True(AskAiSqlGuard.Check("select 'pg_class; update x' as label /* set_config( */").IsAllowed);
        Assert.True(AskAiSqlGuard.Check("select $tag$ delete; $tag$ as label").IsAllowed);
        Assert.True(AskAiSqlGuard.Check(@"select E'it\'s; drop' as label").IsAllowed);
    }

    [Fact]
    public void An_empty_or_very_long_query_is_refused()
    {
        Assert.False(AskAiSqlGuard.Check("   ").IsAllowed);
        Assert.False(AskAiSqlGuard.Check("select " + new string('x', 5_000)).IsAllowed);
    }
}
