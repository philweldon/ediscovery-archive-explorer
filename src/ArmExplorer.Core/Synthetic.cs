namespace ArmExplorer.Core;

/// <summary>
/// Generates an invented workspace with known answers. The layout follows the storage pattern the resolver looks for; it is a test
/// fixture, not a statement about any particular Relativity release.
/// </summary>
public static class Synthetic
{
    public const long Doc0 = 2_000_000, Ent0 = 1_003_000, Set0 = 1_002_000, Rec0 = 500_000_000; public const int Custodians = 50, Sets = 4;
    public static void Create(string path, long n, string tempDir = null)
    {
        File.Delete(path); using var db = new DuckDb(path, false, 0, tempDir); using var c = db.Connect(); c.Exec("CREATE SCHEMA \"EDDSDBO\""); c.Exec("USE \"EDDSDBO\"");
        c.Exec("CREATE TABLE \"ObjectType\"(\"ArtifactID\" BIGINT, \"DescriptorArtifactTypeID\" INTEGER, \"Name\" VARCHAR)"); c.Exec("INSERT INTO \"ObjectType\" VALUES (1000010,10,'Document'),(1000011,1000015,'Entity'),(1000012,1000020,'Production Information'),(1000013,17,'Production')");
        c.Exec("CREATE TABLE \"ArtifactType\"(\"ArtifactTypeID\" INTEGER, \"ArtifactType\" VARCHAR)"); c.Exec("INSERT INTO \"ArtifactType\" VALUES (10,'Document'),(1000015,'Entity'),(1000020,'ProductionInformation'),(17,'Production')");
        c.Exec("CREATE TABLE \"Field\"(\"ArtifactID\" BIGINT, \"DisplayName\" VARCHAR, \"FieldTypeID\" INTEGER, \"FieldArtifactTypeID\" INTEGER, \"ArtifactViewFieldID\" BIGINT, \"CodeTypeID\" BIGINT, \"AssociativeArtifactTypeID\" INTEGER, \"FieldCategoryID\" INTEGER)");
        c.Exec("""
          INSERT INTO "Field" VALUES (1003667,'Control Number',0,10,9001,NULL,NULL,2),(1003668,'Custodian',10,10,9002,NULL,1000015,0),(1003669,'All Custodian',13,10,9003,NULL,1000015,0),
          (1003670,'File Name',0,10,9004,NULL,NULL,0),(1003671,'Date Sent',2,10,9005,NULL,NULL,0),(1003672,'File Size',6,10,9006,NULL,NULL,0),(1003673,'Has Images',3,10,9007,NULL,NULL,0),
          (1003674,'Responsiveness',5,10,9008,1000031,NULL,0),(1003675,'Issues',8,10,9009,1000032,NULL,0),(1003676,'Legacy ID',0,10,9010,NULL,NULL,0),(1003677,'Extracted Text',4,10,9011,NULL,NULL,0),
          (1003690,'All Custodian (reflected)',13,1000015,9020,NULL,10,0),
          (1003700,'Production::Begin Bates',0,1000020,9030,NULL,NULL,0),(1003701,'Production::End Bates',0,1000020,9031,NULL,NULL,0),(1003702,'Production::Production Set',10,1000020,9032,NULL,17,0),(1003703,'Document',10,1000020,9033,NULL,10,0)
          """);
        c.Exec("CREATE TABLE \"ArtifactViewField\"(\"ArtifactViewFieldID\" BIGINT, \"HeaderName\" VARCHAR, \"ColumnName\" VARCHAR)");
        c.Exec("INSERT INTO \"ArtifactViewField\" VALUES (9001,'Control Number','ControlNumber'),(9002,'Custodian','Custodian'),(9003,'All Custodian','AllCustodian'),(9004,'File Name','FileName'),(9005,'Date Sent','DateSent'),(9006,'File Size','FileSize'),(9007,'Has Images','HasImages'),(9008,'Responsiveness','Responsiveness'),(9009,'Issues','Issues'),(9010,'Legacy ID','LegacyID'),(9011,'Extracted Text','ExtractedText'),(9030,'Production::Begin Bates','BeginBates'),(9031,'Production::End Bates','EndBates'),(9032,'Production::Production Set','ProductionSet'),(9033,'Document','Document')");
        c.Exec("CREATE TABLE \"ObjectsFieldRelation\"(\"RelationalTableSchemaName\" VARCHAR, \"FieldArtifactId1\" BIGINT, \"FieldArtifactId2\" BIGINT, \"RelationalTableFieldColumnName1\" VARCHAR, \"RelationalTableFieldColumnName2\" VARCHAR)"); c.Exec("INSERT INTO \"ObjectsFieldRelation\" VALUES ('f1003669f1003690',1003669,1003690,'f1003669ArtifactID','f1003690ArtifactID')");
        c.Exec("CREATE TABLE \"Code\"(\"ArtifactID\" BIGINT, \"CodeTypeID\" BIGINT, \"Name\" VARCHAR)"); c.Exec("INSERT INTO \"Code\" VALUES (1036001,1000031,'Responsive'),(1036002,1000031,'Not Responsive'),(1036011,1000032,'Fraud'),(1036012,1000032,'Pricing; Rebates'),(1036013,1000032,'Überprüfung 審査')");
        // Document i: custodian (i*7)%50, empty for every 97th; two deliberate duplicate control numbers when n >= 100.
        c.Exec($"""
          CREATE TABLE "Document" AS SELECT {Doc0}+i AS "ArtifactID", 'DOC' || lpad(CAST(CASE WHEN i IN (11,12) AND {n}>=100 THEN i-10 ELSE i END AS VARCHAR),9,'0') AS "ControlNumber",
            CASE WHEN i%97=0 THEN NULL ELSE {Ent0}+(i*7)%{Custodians} END AS "Custodian", 'file_' || i || CASE i%4 WHEN 0 THEN '.msg' WHEN 1 THEN '.docx' WHEN 2 THEN '.pdf' ELSE '.xlsx' END AS "FileName",
            CASE WHEN i%13=0 THEN NULL ELSE TIMESTAMP '2015-01-01' + to_seconds((i*7919)%315360000) END AS "DateSent", CAST((i*104729)%50000000 AS DOUBLE) AS "FileSize", i%3=0 AS "HasImages",
            lpad(CAST(i AS VARCHAR),10,'0') AS "LegacyID", CASE WHEN i%5=0 THEN '' WHEN i%5=1 THEN NULL ELSE 'note' END AS "Memo" FROM range({n}) t(i)
          """);
        c.Exec($"CREATE TABLE \"Entity\" AS SELECT {Ent0}+k AS \"ArtifactID\", CASE k WHEN 0 THEN 'Müller; Jürgen' WHEN 1 THEN '山田 太郎' ELSE 'Person, ' || lpad(CAST(k AS VARCHAR),3,'0') END AS \"FullName\" FROM range({Custodians}) t(k)");
        c.Exec($"CREATE TABLE \"Production\" AS SELECT {Set0}+k AS \"ArtifactID\", 'PROD' || lpad(CAST(k+1 AS VARCHAR),3,'0') AS \"Name\" FROM range({Sets}) t(k)");
        c.Exec($"CREATE TABLE \"Artifact\" AS SELECT \"ArtifactID\", 1000015 AS \"ArtifactTypeID\", \"FullName\" AS \"TextIdentifier\" FROM \"Entity\" UNION ALL SELECT \"ArtifactID\", 17, \"Name\" FROM \"Production\" UNION ALL SELECT \"ArtifactID\", 10, \"ControlNumber\" FROM \"Document\"");
        // All Custodian: 1 to 3 distinct people per document, always including the custodian.
        c.Exec($"CREATE TABLE \"f1003669f1003690\" AS SELECT {Doc0}+i AS \"f1003669ArtifactID\", {Ent0}+((i*7)+j*11)%{Custodians} AS \"f1003690ArtifactID\" FROM range({n}) t(i), range(3) u(j) WHERE j <= i%3 AND i%97<>0");
        c.Exec($"CREATE TABLE \"ZCodeArtifact_1000031\" AS SELECT 1036001+i%2 AS \"CodeArtifactID\", {Doc0}+i AS \"AssociatedArtifactID\" FROM range({n}) t(i) WHERE i%3<>0"); c.Exec($"CREATE TABLE \"ZCodeArtifact_1000032\" AS SELECT 1036011+j AS \"CodeArtifactID\", {Doc0}+i AS \"AssociatedArtifactID\" FROM range({n}) t(i), range(3) u(j) WHERE i%10=j OR i%20=j+3");
        // Set 1: every 4th document. Set 2: every 8th. Set 3: every 100th. Set 4: empty. Plus one repeated Bates number, one blank and one orphan.
        c.Exec($"CREATE TABLE \"ProductionInformation\" AS SELECT {Rec0}+i*4+s AS \"ArtifactID\", {Doc0}+i AS \"Document\", {Set0}+s AS \"ProductionSet\", CASE WHEN i=16 AND s=0 AND {n}>=100 THEN 'ABC' || lpad('12',10,'0') WHEN i=20 AND s=0 THEN NULL ELSE (CASE s WHEN 0 THEN 'ABC' WHEN 1 THEN 'XYZ' ELSE 'QQ-' END) || lpad(CAST(i AS VARCHAR),10,'0') END AS \"BeginBates\", CASE WHEN i=20 AND s=0 THEN NULL ELSE (CASE s WHEN 0 THEN 'ABC' WHEN 1 THEN 'XYZ' ELSE 'QQ-' END) || lpad(CAST(i+2 AS VARCHAR),10,'0') END AS \"EndBates\" FROM range({n}) t(i), range(3) u(s) WHERE (s=0 AND i%4=0) OR (s=1 AND i%8=0) OR (s=2 AND i%100=0)");
        c.Exec($"INSERT INTO \"ProductionInformation\" VALUES ({Rec0 - 1}, 1999999, {Set0}, 'ABC9999999999', 'ABC9999999999')"); c.Exec("CHECKPOINT");
    }
}
