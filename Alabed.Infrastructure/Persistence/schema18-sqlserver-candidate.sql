-- Schema18 candidate AFTER schema17. NOT executed against SQL Server.
-- Immutable invoice revision rows. Additive only.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID('dbo.InvoiceRevisions') IS NULL
CREATE TABLE dbo.InvoiceRevisions (
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    DocumentKind int NOT NULL,
    DocumentId uniqueidentifier NOT NULL,
    RevisionNo int NOT NULL,
    AtUtc datetime2 NOT NULL,
    ShopLocalTime datetime2 NOT NULL,
    ShopZoneId nvarchar(100) NOT NULL,
    Reason nvarchar(500) NOT NULL,
    TotalAfterPiastres bigint NOT NULL,
    BeforeJson nvarchar(max) NOT NULL,
    AfterJson nvarchar(max) NOT NULL,
    StockEffectJson nvarchar(max) NOT NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name='IX_InvoiceRevisions_DocumentKind_DocumentId_RevisionNo')
CREATE UNIQUE INDEX IX_InvoiceRevisions_DocumentKind_DocumentId_RevisionNo ON dbo.InvoiceRevisions(DocumentKind, DocumentId, RevisionNo);
EXEC sys.sp_executesql N'CREATE OR ALTER TRIGGER dbo.trg_InvoiceRevisions_immutable ON dbo.InvoiceRevisions AFTER UPDATE, DELETE AS BEGIN SET NOCOUNT ON; RAISERROR(''revisions are immutable'',16,1); ROLLBACK TRANSACTION; END';
COMMIT TRANSACTION;
