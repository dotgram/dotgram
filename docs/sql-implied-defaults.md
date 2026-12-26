# SQL implied defaults

Where a dialect's own reference names the default of a clause — RESTRICT for PostgreSQL's `DROP
TABLE`, ASC for a key of an `ORDER BY`, ALL after `SELECT` — that dialect's parser of `DotGram.Sql`
reads the clause left out as the default written: the property holds the default, and a flag beside
it, named for the property with `Omitted` after it, says that the word was not there. The flag is a
spelling, as `AsKeyword` is, so `ORDER BY a` and `ORDER BY a ASC` are unequal trees and one tree under
`SqlComparer.Semantic`, and each writer gives each text back as it came.

Where the reference names no default the property stays null, as it always was: the two forms are
two trees under either comparison, since nothing here says they mean the same. A tree built by hand
with the property null is written as before. The flag leaves the word out only beside the default:
beside any other value the writer passes over it and writes the value, so a parsed tree whose value
is changed and nothing else (`item with { Direction = SortDirection.Desc }` on a parsed `ORDER BY
a`) prints `ORDER BY a DESC`, never a statement that means the default. A writer that cannot leave
the word out — the standard's `DROP DOMAIN` and `DROP COLLATION` demand one — refuses the flag
beside the default as it refuses a null.

A default is set only from an open text, and each row says which:

- **PostgreSQL**: the PostgreSQL 18 manual, `https://www.postgresql.org/docs/18/<page>.html`.
- **T-SQL**: the Transact-SQL reference, MicrosoftDocs/sql-docs at `8c0865af`, paths under
  [`docs/t-sql/`](https://github.com/MicrosoftDocs/sql-docs/tree/8c0865af1c66c1deab003081210d03aed5d2719f/docs/t-sql).
- **The standard**: the July 1992 draft of SQL-92, by subclause and rule. It is the open text of an
  earlier edition: the SQL:2023 parser takes a default from it only where SQL:2023 has the same
  construct, and none of these rows is among the places ISO/IEC 9075-2:2023 lists as
  implementation-defined defaults (its items `ID…`). Where an edition's text is not open, no
  default is set.

## Where the parser sets a default

### PostgreSQL

| Property | Default | Flag | Left out | Written | Source |
| --- | --- | --- | --- | --- | --- |
| `DropTable.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP TABLE t` | `DROP TABLE t RESTRICT` | `sql-droptable`, RESTRICT |
| `DropView.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP VIEW v`, `DROP MATERIALIZED VIEW v` | `… RESTRICT` | `sql-dropview`, `sql-dropmaterializedview`, RESTRICT |
| `DropSchema.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP SCHEMA s` | `DROP SCHEMA s RESTRICT` | `sql-dropschema`, RESTRICT |
| `DropSequence.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP SEQUENCE s` | `DROP SEQUENCE s RESTRICT` | `sql-dropsequence`, RESTRICT |
| `DropCollation.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP COLLATION c` | `DROP COLLATION c RESTRICT` | `sql-dropcollation`, RESTRICT |
| `DropDomain.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP DOMAIN d` | `DROP DOMAIN d RESTRICT` | `sql-dropdomain`, RESTRICT |
| `DropType.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP TYPE t` | `DROP TYPE t RESTRICT` | `sql-droptype`, RESTRICT |
| `DropRoutine.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP FUNCTION f`, `PROCEDURE`, `ROUTINE`, `AGGREGATE` | `… RESTRICT` | `sql-dropfunction`, `sql-dropprocedure`, `sql-dropaggregate`, RESTRICT; `sql-droproutine` sends the reader to them |
| `DropTrigger.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP TRIGGER g ON t` | `… RESTRICT` | `sql-droptrigger`, RESTRICT |
| `DropObject.Behavior` | RESTRICT | `BehaviorOmitted` | `DROP INDEX i`, and DROP of a foreign table, text search parser, dictionary, template or configuration, access method, event trigger, extension, foreign-data wrapper, language, server, rule, operator, operator class or family, transform | `… RESTRICT` | the kind's `sql-drop…` page, RESTRICT |
| `TruncateTable.Behavior` | RESTRICT | `BehaviorOmitted` | `TRUNCATE t` | `TRUNCATE t RESTRICT` | `sql-truncate`, RESTRICT |
| `TruncateTable.Identity` | CONTINUE IDENTITY | `IdentityOmitted` | `TRUNCATE t` | `TRUNCATE t CONTINUE IDENTITY` | `sql-truncate`, CONTINUE IDENTITY |
| `SortItem.Direction` | ASC | `DirectionOmitted` | `ORDER BY a` of a query, an aggregate's argument, WITHIN GROUP and a window | `ORDER BY a ASC` | `sql-select`, ORDER BY Clause; `sql-expressions` 4.2.7 and 4.2.8 send the reader to it |
| `IndexElement.Direction` | ASC | `DirectionOmitted` | `EXCLUDE (a WITH =)` | `EXCLUDE (a ASC WITH =)` | `sql-createtable`, EXCLUDE, which takes the index's element |
| `Query.Select.Quantifier` | ALL | `QuantifierOmitted` | `SELECT a FROM t` | `SELECT ALL a FROM t` | `sql-select`, Description |
| `SetParameter.Scope` | SESSION | `ScopeOmitted` | `SET a TO 1` | `SET SESSION a TO 1` | `sql-set`, SESSION |
| `SetTimeZone.Scope` | SESSION | `ScopeOmitted` | `SET TIME ZONE 'UTC'` | `SET SESSION TIME ZONE 'UTC'` | `sql-set`, SESSION |
| `SetRole.Scope` | SESSION | `ScopeOmitted` | `SET ROLE r` | `SET SESSION ROLE r` | `sql-set-role`, Description, sending the reader to `sql-set` |
| `SetSessionAuthorization.Scope` | SESSION | `ScopeOmitted` | `SET SESSION AUTHORIZATION u` | `SET SESSION SESSION AUTHORIZATION u` | `sql-set-session-authorization`, Description, sending the reader to `sql-set` |
| `WindowFrame.Exclusion` | EXCLUDE NO OTHERS | `ExclusionOmitted` | `ROWS UNBOUNDED PRECEDING` | `… EXCLUDE NO OTHERS` | `sql-select`, WINDOW Clause; `sql-expressions` 4.2.8 |
| `ReferencesSpecification.OnDelete` | NO ACTION | `OnDeleteOmitted` | `REFERENCES u` | `REFERENCES u ON DELETE NO ACTION` | `sql-createtable`, REFERENCES, NO ACTION |
| `ReferencesSpecification.OnUpdate` | NO ACTION | `OnUpdateOmitted` | `REFERENCES u` | `REFERENCES u ON UPDATE NO ACTION` | `sql-createtable`, REFERENCES, NO ACTION |
| `ReferencesSpecification.Match` | MATCH SIMPLE | `MatchOmitted` | `REFERENCES u` | `REFERENCES u MATCH SIMPLE` | `sql-createtable`, REFERENCES |
| `ConstraintCharacteristics.Enforced` | ENFORCED, on a foreign key or a CHECK | `EnforcedOmitted` | `REFERENCES u`, `CHECK (a > 0)`, `REFERENCES u DEFERRABLE`: such a constraint has its characteristics whether or not any is written | `REFERENCES u ENFORCED` | `sql-createtable`, ENFORCED |
| `Commit.Chain` | NO CHAIN | `ChainOmitted` | `COMMIT`, `END` | `COMMIT AND NO CHAIN` | `sql-commit`, `sql-end`, AND CHAIN: no new transaction unless it is written |
| `Rollback.Chain` | NO CHAIN | `ChainOmitted` | `ROLLBACK`, `ABORT`, not to a savepoint | `ROLLBACK AND NO CHAIN` | `sql-rollback`, `sql-abort`, AND CHAIN, the same |
| `CursorProperties.Holdability` | WITHOUT HOLD | `HoldabilityOmitted` | `DECLARE c CURSOR FOR …` | `DECLARE c CURSOR WITHOUT HOLD FOR …` | `sql-declare`, WITH HOLD / WITHOUT HOLD |
| `Expression.Trim.Specification` | BOTH | `SpecificationOmitted` | `trim('x' FROM a)` | `trim(BOTH 'x' FROM a)` | `functions-string`, Table 9.9, the `trim … FROM` entry |
| `ParameterDefinition.Mode` | IN | `ModeOmitted` | `DROP FUNCTION f(int)`, and wherever a routine is named by its arguments | `DROP FUNCTION f(IN int)` | `sql-dropfunction`, `sql-dropprocedure`, `sql-dropaggregate`, `sql-alterfunction`, `sql-comment`, argmode |
| `TableContents.AsQuery.Data` | WITH DATA | `DataOmitted` | `CREATE TABLE t AS SELECT 1` | `… WITH DATA` | `sql-createtableas`, WITH [ NO ] DATA |
| `Limit.Count` | the number 1, which has no span | `CountOmitted` | `FETCH FIRST ROW ONLY` | `FETCH FIRST 1 ROW ONLY` | `sql-select`, LIMIT Clause |
| `DataType.DateTime.TimeZone` | WITHOUT TIME ZONE | `TimeZoneOmitted` | `timestamp`, `time` | `timestamp without time zone` | `datatype-datetime`, 8.5 and 8.5.1.2 |
| `FetchOrientation.Kind` | FORWARD | `KindOmitted` | `FETCH 5 FROM c`, `FETCH ALL FROM c`, and MOVE | `FETCH FORWARD 5 FROM c` | `sql-fetch`, direction, *count* and ALL; `sql-move` sends the reader to it |

### T-SQL

| Property | Default | Flag | Left out | Written | Source |
| --- | --- | --- | --- | --- | --- |
| `SortItem.Direction` | ASC | `DirectionOmitted` | `ORDER BY a` of a query | `ORDER BY a ASC` | `queries/select-order-by-clause-transact-sql.md`, ASC \| DESC |
| `SortItem.Direction` | ASC | `DirectionOmitted` | `OVER (ORDER BY a)` | `OVER (ORDER BY a ASC)` | `queries/select-over-clause-transact-sql.md`, { ASC \| DESC } |
| `SortItem.Direction` | ASC | `DirectionOmitted` | `WITHIN GROUP (ORDER BY a)` | `WITHIN GROUP (ORDER BY a ASC)` | `functions/string-agg-transact-sql.md`, `percentile-cont-…`, `percentile-disc-…`, `approx-percentile-cont-…`, `approx-percentile-disc-…` |
| `SortItem.Direction` | ASC | `DirectionOmitted` | a key's column of a table constraint, `PRIMARY KEY (a)` | `PRIMARY KEY (a ASC)` | `statements/create-table-transact-sql.md` and `statements/alter-table-table-constraint-transact-sql.md`, ASC \| DESC |
| `IndexElement.Direction` | ASC | `DirectionOmitted` | `CREATE INDEX i ON t (a)` | `CREATE INDEX i ON t (a ASC)` | `statements/create-index-transact-sql.md`, ASC \| DESC |
| `Query.Select.Quantifier` | ALL | `QuantifierOmitted` | `SELECT a FROM t` | `SELECT ALL a FROM t` | `queries/select-clause-transact-sql.md`, ALL |
| `Expression.JsonObject.Nulls` | NULL ON NULL | `NullsOmitted` | `JSON_OBJECT('a': 1)` | `JSON_OBJECT('a': 1 NULL ON NULL)` | `functions/json-object-transact-sql.md`, json_null_clause |
| `Expression.JsonArray.Nulls` | ABSENT ON NULL | `NullsOmitted` | `JSON_ARRAY(1)` | `JSON_ARRAY(1 ABSENT ON NULL)` | `functions/json-array-transact-sql.md`, json_null_clause |
| `Expression.JsonObjectAggregate.Nulls` | NULL ON NULL | `NullsOmitted` | `JSON_OBJECTAGG('a': b)` | `JSON_OBJECTAGG('a': b NULL ON NULL)` | `functions/json-objectagg-transact-sql.md`, json_null_clause |
| `Expression.JsonArrayAggregate.Nulls` | ABSENT ON NULL | `NullsOmitted` | `JSON_ARRAYAGG(b)` | `JSON_ARRAYAGG(b ABSENT ON NULL)` | `functions/json-arrayagg-transact-sql.md`, json_null_clause |
| `ReferencesSpecification.OnDelete` | NO ACTION | `OnDeleteOmitted` | `REFERENCES u` | `REFERENCES u ON DELETE NO ACTION` | `statements/create-table-transact-sql.md` and the ALTER TABLE constraint pages, ON DELETE |
| `ReferencesSpecification.OnUpdate` | NO ACTION | `OnUpdateOmitted` | `REFERENCES u` | `REFERENCES u ON UPDATE NO ACTION` | the same pages, ON UPDATE |
| `Expression.Trim.Specification` | BOTH | `SpecificationOmitted` | `TRIM('x' FROM a)` | `TRIM(BOTH 'x' FROM a)` | `functions/trim-transact-sql.md`, LEADING \| TRAILING \| BOTH |
| `CreateCertificate.ActiveForBeginDialog` | ON | `ActiveForBeginDialogOmitted` | `CREATE CERTIFICATE c FROM FILE = 'x'` | `… ACTIVE FOR BEGIN_DIALOG = ON` | `statements/create-certificate-transact-sql.md`, ACTIVE FOR BEGIN_DIALOG |
| `SampleClause.Method` | SYSTEM | `MethodOmitted` | `TABLESAMPLE (10 PERCENT)` | `TABLESAMPLE SYSTEM (10 PERCENT)` | `queries/from-transact-sql.md`, SYSTEM; set so since 0.4.0 |

### The standard

SQL:2023 is the parser `SqlParser.StandardSql()`, SQL-92 `SqlParser.StandardSql(StandardSqlVersion.Sql92)`;
each sets the rows of the constructs it reads.

| Property | Default | Flag | Left out | Written | Source | Read by |
| --- | --- | --- | --- | --- | --- | --- |
| `SortItem.Direction` | ASC | `DirectionOmitted` | `ORDER BY a` of a query | `ORDER BY a ASC` | SQL-92 13.1 GR 3)a), 20.2 GR 5)a) | SQL:2023, SQL-92 |
| `Query.Select.Quantifier` | ALL | `QuantifierOmitted` | `SELECT a FROM t` | `SELECT ALL a FROM t` | SQL-92 7.9 GR 1): without DISTINCT no duplicate is eliminated | SQL:2023, SQL-92 |
| `ReferencesSpecification.OnUpdate` | NO ACTION | `OnUpdateOmitted` | `REFERENCES u` | `REFERENCES u ON UPDATE NO ACTION` | SQL-92 11.8 SR 8) | SQL:2023 |
| `ReferencesSpecification.OnDelete` | NO ACTION | `OnDeleteOmitted` | `REFERENCES u` | `REFERENCES u ON DELETE NO ACTION` | SQL-92 11.8 SR 9) | SQL:2023 |
| `Expression.Trim.Specification` | BOTH | `SpecificationOmitted` | `TRIM(FROM a)`, `TRIM(a)` | `TRIM(BOTH FROM a)` | SQL-92 6.7 SR 6)b) and d) | SQL:2023, SQL-92 |
| `DeclareLocalTemporaryTable.OnCommit` | ON COMMIT DELETE ROWS | `OnCommitOmitted` | `DECLARE LOCAL TEMPORARY TABLE t (a INT)` | `… ON COMMIT DELETE ROWS` | SQL-92 13.11 SR 5) | SQL:2023 |
| `CreateView.CheckOption` | CASCADED | `CheckOptionOmitted` | `WITH CHECK OPTION`, read before as `Unqualified` | `WITH CASCADED CHECK OPTION` | SQL-92 11.19 SR 13) | SQL:2023 |

## Where the reference names none

The property stays null in these places, and the word written makes another tree.

| Dialect | Place | Property | Why |
| --- | --- | --- | --- |
| PostgreSQL | DROP CONVERSION, STATISTICS, PUBLICATION, POLICY, SUBSCRIPTION, CAST | `Behavior` | each page says only that the words have no effect |
| PostgreSQL | `SET SCHEMA`, `SET NAMES`, `SET XML OPTION` | `Scope` | `sql-set` describes the first two as aliases and does not name the third |
| PostgreSQL | `trim(a)`, `trim(a, 'x')`, without FROM | `Specification` | Table 9.9's entry for that form names no default |
| PostgreSQL | `ON CONFLICT (a)` | `IndexElement.Direction` | `sql-insert` has no ASC or DESC in its conflict target |
| PostgreSQL | a partition key | `IndexElement.Direction` | the key takes no direction |
| PostgreSQL | a UNIQUE or PRIMARY KEY with attributes | `Enforced` | the constraint takes neither ENFORCED nor NOT ENFORCED |
| T-SQL | `JSON_ARRAYAGG(b ORDER BY b)`, the ORDER of BULK INSERT, OPENROWSET(BULK) and a CLR function | `SortItem.Direction` | the pages name no direction default |
| T-SQL | an index written in CREATE TABLE, `INDEX i (a)`; a column constraint's key | `IndexElement.Direction`, `SortItem.Direction` | the pages name no direction default there |
| T-SQL | REFERENCES | `Match` | T-SQL has no MATCH |
| The standard | the ORDER BY of a window, an aggregate's argument, WITHIN GROUP | `SortItem.Direction` | the 1992 text has none of them, and its rule for a missing DESC is a query's and a cursor's |
| The standard | REFERENCES | `Match` | SQL-92 has no MATCH SIMPLE; a missing match type is its own rule |

## Not treated as implied

What a reference names only under a condition, or leaves to the implementation, is not set either.

| Property | Why |
| --- | --- |
| `SortItem.NullOrdering`, `IndexElement.Nulls` | PostgreSQL's default depends on the direction beside it; in the standard it is implementation-defined (ISO/IEC 9075-2:2023, implementation-defined item ID133) |
| `Constraint.Unique.Nulls` | implementation-defined in the standard (ID106) |
| `CreateTable.OnCommit` | the standard's and PostgreSQL's defaults hold only for a temporary table, and differ |
| `ConstraintCharacteristics.Deferrable`, `Timing` | INITIALLY IMMEDIATE is named only for a deferrable constraint |
| lengths, precisions and scales of types | by context in T-SQL, implementation-defined in the standard (ID062, ID068, ID069) |
| `GroupByClause.Quantifier` (T-SQL `GROUP BY ALL`) | another construct, not the quantifier of the standard's GROUP BY |
| `SetSessionCharacteristics.Scope`, `SetTransactionSnapshot.Scope` | the statements have no scope word |
| PostgreSQL's DROP TABLESPACE | it reads no CASCADE or RESTRICT |
