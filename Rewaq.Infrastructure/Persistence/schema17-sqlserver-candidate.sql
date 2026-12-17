-- PO67 schema17 candidate AFTER schema16. NOT executed against SQL Server.
-- Review and execute through the Windows/SQL Server migration gate before production.
-- NULL means legacy unknown; never zone-backfill persisted dates or event identity.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF COL_LENGTH('dbo.StockMovements','BusinessDate') IS NULL ALTER TABLE dbo.StockMovements ADD BusinessDate date NULL;
IF COL_LENGTH('dbo.StockMovements','IsCancellation') IS NULL ALTER TABLE dbo.StockMovements ADD IsCancellation bit NULL;
IF COL_LENGTH('dbo.SalesInvoices','VoidBusinessDate') IS NULL ALTER TABLE dbo.SalesInvoices ADD VoidBusinessDate date NULL;
IF COL_LENGTH('dbo.PurchaseInvoices','VoidBusinessDate') IS NULL ALTER TABLE dbo.PurchaseInvoices ADD VoidBusinessDate date NULL;
IF COL_LENGTH('dbo.SalesReturns','VoidBusinessDate') IS NULL ALTER TABLE dbo.SalesReturns ADD VoidBusinessDate date NULL;
IF COL_LENGTH('dbo.PurchaseReturns','VoidBusinessDate') IS NULL ALTER TABLE dbo.PurchaseReturns ADD VoidBusinessDate date NULL;
-- Dynamic statements allow SQL Server to compile references after ALTER adds columns.
EXEC sys.sp_executesql N'UPDATE m SET BusinessDate=d.Date FROM dbo.StockMovements m JOIN dbo.SalesReturns d ON d.Id=m.SourceDocId WHERE m.BusinessDate IS NULL AND m.SourceDocType=3 AND m.MovementType=4';
EXEC sys.sp_executesql N'UPDATE m SET BusinessDate=d.Date FROM dbo.StockMovements m JOIN dbo.PurchaseReturns d ON d.Id=m.SourceDocId WHERE m.BusinessDate IS NULL AND m.SourceDocType=4 AND m.MovementType=5';
EXEC sys.sp_executesql N'UPDATE m SET BusinessDate=d.Date FROM dbo.StockMovements m JOIN dbo.StockCountSessions d ON d.Id=m.SourceDocId WHERE m.BusinessDate IS NULL AND m.SourceDocType=6 AND m.MovementType=7';
EXEC sys.sp_executesql N'UPDATE m SET BusinessDate=d.Date FROM dbo.StockMovements m JOIN dbo.StockTransfers d ON d.Id=m.SourceDocId WHERE m.BusinessDate IS NULL AND m.SourceDocType=10 AND m.MovementType IN (8,9)';
-- PO72: current recorded document Date is accepted, not independently proven historical edit state.
EXEC sys.sp_executesql N'UPDATE m SET BusinessDate=d.Date FROM dbo.StockMovements m JOIN dbo.SalesInvoices d ON d.Id=m.SourceDocId WHERE m.BusinessDate IS NULL AND m.SourceDocType=1 AND m.MovementType=3';
EXEC sys.sp_executesql N'UPDATE m SET BusinessDate=d.Date FROM dbo.StockMovements m JOIN dbo.PurchaseInvoices d ON d.Id=m.SourceDocId WHERE m.BusinessDate IS NULL AND m.SourceDocType=2 AND m.MovementType=1';
COMMIT TRANSACTION;
