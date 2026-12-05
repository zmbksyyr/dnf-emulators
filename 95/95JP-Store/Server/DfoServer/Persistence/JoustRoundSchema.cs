namespace DfoServer.Persistence;

internal static class JoustRoundSchema
{
    // 每期冠军战绩：结算时按回合号幂等写入（首个结算者落库），供客户端"过往战绩"页读取。
    // winner_support/total_pool 为该回合冠军支持额与奖池总额（首结算时冻结的快照），旧库由迁移223补列。
    internal const string Sql = """
        CREATE TABLE joust_rounds(
          round INTEGER PRIMARY KEY,
          champion INTEGER NOT NULL CHECK(champion BETWEEN 0 AND 255),
          multiplier REAL NOT NULL,
          settled_unix INTEGER NOT NULL,
          winner_support INTEGER NOT NULL DEFAULT 0,
          total_pool INTEGER NOT NULL DEFAULT 0
        ) STRICT;
        """;
}
