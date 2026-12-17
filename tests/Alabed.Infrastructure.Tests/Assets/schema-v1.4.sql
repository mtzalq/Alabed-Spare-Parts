CREATE TABLE "AppSettings" (
    "Key" TEXT NOT NULL CONSTRAINT "PK_AppSettings" PRIMARY KEY,
    "Value" TEXT NOT NULL
);


CREATE TABLE "AuditLogs" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_AuditLogs" PRIMARY KEY,
    "At" TEXT NOT NULL,
    "UserId" TEXT NULL,
    "Action" TEXT NOT NULL,
    "DocumentKind" INTEGER NULL,
    "DocumentId" TEXT NULL,
    "LinkedDocumentIds" TEXT NULL,
    "Reason" TEXT NULL
);


CREATE TABLE "DocumentSequences" (
    "DocType" INTEGER NOT NULL CONSTRAINT "PK_DocumentSequences" PRIMARY KEY,
    "LastNumber" INTEGER NOT NULL
);


CREATE TABLE "DrawerCountSessions" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_DrawerCountSessions" PRIMARY KEY,
    "CashBoxId" TEXT NOT NULL,
    "Date" TEXT NOT NULL,
    "CountedTotal" INTEGER NOT NULL,
    "BookBalance" INTEGER NOT NULL,
    "DenominationsJson" TEXT NULL
);


CREATE TABLE "ExpenseCategories" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ExpenseCategories" PRIMARY KEY,
    "Name" TEXT NOT NULL
);


CREATE TABLE "MessageLogs" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_MessageLogs" PRIMARY KEY,
    "PartyId" TEXT NOT NULL,
    "TemplateKey" TEXT NULL,
    "Body" TEXT NOT NULL,
    "SentAt" TEXT NOT NULL,
    "Channel" TEXT NOT NULL
);


CREATE TABLE "MessageTemplates" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_MessageTemplates" PRIMARY KEY,
    "Key" TEXT NOT NULL,
    "Body" TEXT NOT NULL
);


CREATE TABLE "PaymentMethods" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PaymentMethods" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "IsActive" INTEGER NOT NULL
);


CREATE TABLE "PriceLists" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PriceLists" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "IsDefault" INTEGER NOT NULL,
    "IsActive" INTEGER NOT NULL
);


CREATE TABLE "ProductCategories" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ProductCategories" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "ParentId" TEXT NULL,
    "IsActive" INTEGER NOT NULL,
    CONSTRAINT "FK_ProductCategories_ProductCategories_ParentId" FOREIGN KEY ("ParentId") REFERENCES "ProductCategories" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "Reminders" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Reminders" PRIMARY KEY,
    "RelatedType" TEXT NOT NULL,
    "RelatedId" TEXT NOT NULL,
    "Text" TEXT NOT NULL,
    "DueDate" TEXT NOT NULL,
    "IsDone" INTEGER NOT NULL
);


CREATE TABLE "Units" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Units" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "IsActive" INTEGER NOT NULL
);


CREATE TABLE "Warehouses" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Warehouses" PRIMARY KEY,
    "Name" TEXT NOT NULL,
    "IsActive" INTEGER NOT NULL
);


CREATE TABLE "Parties" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Parties" PRIMARY KEY,
    "Code" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "Type" INTEGER NOT NULL,
    "Phone" TEXT NULL,
    "Address" TEXT NULL,
    "CreditLimit" INTEGER NULL,
    "DefaultPriceListId" TEXT NULL,
    "IsActive" INTEGER NOT NULL,
    CONSTRAINT "FK_Parties_PriceLists_DefaultPriceListId" FOREIGN KEY ("DefaultPriceListId") REFERENCES "PriceLists" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "Products" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_Products" PRIMARY KEY,
    "Code" TEXT NOT NULL,
    "Name" TEXT NOT NULL,
    "Barcode" TEXT NULL,
    "CategoryId" TEXT NULL,
    "BaseUnitId" TEXT NOT NULL,
    "IsActive" INTEGER NOT NULL,
    "TracksExpiry" INTEGER NOT NULL,
    "MinStock" INTEGER NULL,
    CONSTRAINT "FK_Products_ProductCategories_CategoryId" FOREIGN KEY ("CategoryId") REFERENCES "ProductCategories" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_Products_Units_BaseUnitId" FOREIGN KEY ("BaseUnitId") REFERENCES "Units" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "PartyOpeningBalances" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PartyOpeningBalances" PRIMARY KEY,
    "PartyId" TEXT NOT NULL,
    "Amount" INTEGER NOT NULL,
    "Side" INTEGER NOT NULL,
    "Date" TEXT NOT NULL,
    CONSTRAINT "FK_PartyOpeningBalances_Parties_PartyId" FOREIGN KEY ("PartyId") REFERENCES "Parties" ("Id") ON DELETE CASCADE
);


CREATE TABLE "PartyPayments" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PartyPayments" PRIMARY KEY,
    "Number" TEXT NULL,
    "Date" TEXT NOT NULL,
    "PartyId" TEXT NOT NULL,
    "Direction" INTEGER NOT NULL,
    "Amount" INTEGER NOT NULL,
    "PaymentMethodId" TEXT NOT NULL,
    "Notes" TEXT NULL,
    "Status" INTEGER NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    "VoidedAt" TEXT NULL,
    "VoidReason" TEXT NULL,
    CONSTRAINT "FK_PartyPayments_Parties_PartyId" FOREIGN KEY ("PartyId") REFERENCES "Parties" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PartyPayments_PaymentMethods_PaymentMethodId" FOREIGN KEY ("PaymentMethodId") REFERENCES "PaymentMethods" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "PurchaseInvoices" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PurchaseInvoices" PRIMARY KEY,
    "Number" TEXT NULL,
    "Date" TEXT NOT NULL,
    "DueDate" TEXT NULL,
    "SupplierId" TEXT NULL,
    "SupplierInvoiceNumber" TEXT NULL,
    "WarehouseId" TEXT NULL,
    "Subtotal" INTEGER NOT NULL,
    "DiscountKind" INTEGER NOT NULL,
    "DiscountValue" INTEGER NOT NULL,
    "DiscountAmount" INTEGER NOT NULL,
    "Total" INTEGER NOT NULL,
    "OtherCharges" INTEGER NOT NULL,
    "PaidAmount" INTEGER NOT NULL,
    "PaymentStatus" INTEGER NOT NULL,
    "Status" INTEGER NOT NULL,
    "Notes" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "PostedAt" TEXT NULL,
    "VoidedAt" TEXT NULL,
    "VoidReason" TEXT NULL,
    CONSTRAINT "FK_PurchaseInvoices_Parties_SupplierId" FOREIGN KEY ("SupplierId") REFERENCES "Parties" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PurchaseInvoices_Warehouses_WarehouseId" FOREIGN KEY ("WarehouseId") REFERENCES "Warehouses" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "SalesInvoices" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_SalesInvoices" PRIMARY KEY,
    "Number" TEXT NULL,
    "Date" TEXT NOT NULL,
    "DueDate" TEXT NULL,
    "CustomerId" TEXT NULL,
    "PriceListId" TEXT NULL,
    "WarehouseId" TEXT NULL,
    "Subtotal" INTEGER NOT NULL,
    "DiscountKind" INTEGER NOT NULL,
    "DiscountValue" INTEGER NOT NULL,
    "DiscountAmount" INTEGER NOT NULL,
    "Total" INTEGER NOT NULL,
    "PaidAmount" INTEGER NOT NULL,
    "PaymentStatus" INTEGER NOT NULL,
    "Status" INTEGER NOT NULL,
    "Notes" TEXT NULL,
    "ReceivedAmount" INTEGER NULL,
    "CreatedAt" TEXT NOT NULL,
    "PostedAt" TEXT NULL,
    "VoidedAt" TEXT NULL,
    "VoidReason" TEXT NULL,
    CONSTRAINT "FK_SalesInvoices_Parties_CustomerId" FOREIGN KEY ("CustomerId") REFERENCES "Parties" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SalesInvoices_PriceLists_PriceListId" FOREIGN KEY ("PriceListId") REFERENCES "PriceLists" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SalesInvoices_Warehouses_WarehouseId" FOREIGN KEY ("WarehouseId") REFERENCES "Warehouses" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "ProductAliases" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ProductAliases" PRIMARY KEY,
    "ProductId" TEXT NOT NULL,
    "Alias" TEXT NOT NULL,
    CONSTRAINT "FK_ProductAliases_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE CASCADE
);


CREATE TABLE "ProductUnits" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ProductUnits" PRIMARY KEY,
    "ProductId" TEXT NOT NULL,
    "UnitId" TEXT NOT NULL,
    "ConversionFactor" INTEGER NOT NULL,
    "Barcode" TEXT NULL,
    CONSTRAINT "FK_ProductUnits_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_ProductUnits_Units_UnitId" FOREIGN KEY ("UnitId") REFERENCES "Units" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "StockBatches" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_StockBatches" PRIMARY KEY,
    "ProductId" TEXT NOT NULL,
    "BatchNo" TEXT NOT NULL,
    "ExpiryDate" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    CONSTRAINT "FK_StockBatches_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE CASCADE
);


CREATE TABLE "PaymentAllocations" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PaymentAllocations" PRIMARY KEY,
    "PaymentId" TEXT NOT NULL,
    "InvoiceKind" INTEGER NOT NULL,
    "InvoiceId" TEXT NOT NULL,
    "Amount" INTEGER NOT NULL,
    CONSTRAINT "FK_PaymentAllocations_PartyPayments_PaymentId" FOREIGN KEY ("PaymentId") REFERENCES "PartyPayments" ("Id") ON DELETE CASCADE
);


CREATE TABLE "PurchaseReturns" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PurchaseReturns" PRIMARY KEY,
    "Number" TEXT NULL,
    "Date" TEXT NOT NULL,
    "SupplierId" TEXT NOT NULL,
    "WarehouseId" TEXT NULL,
    "PurchaseInvoiceId" TEXT NULL,
    "Subtotal" INTEGER NOT NULL,
    "Total" INTEGER NOT NULL,
    "RefundMethod" INTEGER NOT NULL,
    "Reason" TEXT NULL,
    "RefundPaymentId" TEXT NULL,
    "Status" INTEGER NOT NULL,
    "Notes" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "PostedAt" TEXT NULL,
    "VoidedAt" TEXT NULL,
    "VoidReason" TEXT NULL,
    CONSTRAINT "FK_PurchaseReturns_Parties_SupplierId" FOREIGN KEY ("SupplierId") REFERENCES "Parties" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PurchaseReturns_PurchaseInvoices_PurchaseInvoiceId" FOREIGN KEY ("PurchaseInvoiceId") REFERENCES "PurchaseInvoices" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PurchaseReturns_Warehouses_WarehouseId" FOREIGN KEY ("WarehouseId") REFERENCES "Warehouses" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "SalesReturns" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_SalesReturns" PRIMARY KEY,
    "Number" TEXT NULL,
    "Date" TEXT NOT NULL,
    "CustomerId" TEXT NOT NULL,
    "WarehouseId" TEXT NULL,
    "SalesInvoiceId" TEXT NULL,
    "Subtotal" INTEGER NOT NULL,
    "Total" INTEGER NOT NULL,
    "RefundMethod" INTEGER NOT NULL,
    "Reason" TEXT NULL,
    "RefundPaymentId" TEXT NULL,
    "Status" INTEGER NOT NULL,
    "Notes" TEXT NULL,
    "CreatedAt" TEXT NOT NULL,
    "PostedAt" TEXT NULL,
    "VoidedAt" TEXT NULL,
    "VoidReason" TEXT NULL,
    CONSTRAINT "FK_SalesReturns_Parties_CustomerId" FOREIGN KEY ("CustomerId") REFERENCES "Parties" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SalesReturns_SalesInvoices_SalesInvoiceId" FOREIGN KEY ("SalesInvoiceId") REFERENCES "SalesInvoices" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SalesReturns_Warehouses_WarehouseId" FOREIGN KEY ("WarehouseId") REFERENCES "Warehouses" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "ProductUnitPrices" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_ProductUnitPrices" PRIMARY KEY,
    "ProductUnitId" TEXT NOT NULL,
    "PriceListId" TEXT NOT NULL,
    "SalePrice" INTEGER NOT NULL,
    CONSTRAINT "FK_ProductUnitPrices_PriceLists_PriceListId" FOREIGN KEY ("PriceListId") REFERENCES "PriceLists" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_ProductUnitPrices_ProductUnits_ProductUnitId" FOREIGN KEY ("ProductUnitId") REFERENCES "ProductUnits" ("Id") ON DELETE CASCADE
);


CREATE TABLE "PurchaseInvoiceLines" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PurchaseInvoiceLines" PRIMARY KEY,
    "InvoiceId" TEXT NOT NULL,
    "LineNo" INTEGER NOT NULL,
    "ProductId" TEXT NOT NULL,
    "ProductUnitId" TEXT NOT NULL,
    "ProductName" TEXT NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "BaseQuantity" INTEGER NOT NULL,
    "UnitCost" INTEGER NOT NULL,
    "DiscountKind" INTEGER NOT NULL,
    "DiscountValue" INTEGER NOT NULL,
    "DiscountAmount" INTEGER NOT NULL,
    "LineTotal" INTEGER NOT NULL,
    "Description" TEXT NULL,
    "BatchNo" TEXT NULL,
    "ExpiryDate" TEXT NULL,
    "BatchId" TEXT NULL,
    CONSTRAINT "FK_PurchaseInvoiceLines_ProductUnits_ProductUnitId" FOREIGN KEY ("ProductUnitId") REFERENCES "ProductUnits" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PurchaseInvoiceLines_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PurchaseInvoiceLines_PurchaseInvoices_InvoiceId" FOREIGN KEY ("InvoiceId") REFERENCES "PurchaseInvoices" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_PurchaseInvoiceLines_StockBatches_BatchId" FOREIGN KEY ("BatchId") REFERENCES "StockBatches" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "SalesInvoiceLines" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_SalesInvoiceLines" PRIMARY KEY,
    "InvoiceId" TEXT NOT NULL,
    "LineNo" INTEGER NOT NULL,
    "ProductId" TEXT NOT NULL,
    "ProductUnitId" TEXT NOT NULL,
    "BatchId" TEXT NULL,
    "ProductName" TEXT NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "BaseQuantity" INTEGER NOT NULL,
    "UnitPrice" INTEGER NOT NULL,
    "DiscountKind" INTEGER NOT NULL,
    "DiscountValue" INTEGER NOT NULL,
    "DiscountAmount" INTEGER NOT NULL,
    "LineTotal" INTEGER NOT NULL,
    "Description" TEXT NULL,
    CONSTRAINT "FK_SalesInvoiceLines_ProductUnits_ProductUnitId" FOREIGN KEY ("ProductUnitId") REFERENCES "ProductUnits" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SalesInvoiceLines_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SalesInvoiceLines_SalesInvoices_InvoiceId" FOREIGN KEY ("InvoiceId") REFERENCES "SalesInvoices" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_SalesInvoiceLines_StockBatches_BatchId" FOREIGN KEY ("BatchId") REFERENCES "StockBatches" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "StockMovements" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_StockMovements" PRIMARY KEY,
    "ProductId" TEXT NOT NULL,
    "WarehouseId" TEXT NOT NULL,
    "BatchId" TEXT NULL,
    "BaseQuantity" INTEGER NOT NULL,
    "UnitCost" INTEGER NULL,
    "CostUnknown" INTEGER NOT NULL,
    "MovementType" INTEGER NOT NULL,
    "SourceDocType" INTEGER NOT NULL,
    "SourceDocId" TEXT NOT NULL,
    "Date" TEXT NOT NULL,
    "CreatedAt" TEXT NOT NULL,
    CONSTRAINT "FK_StockMovements_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_StockMovements_StockBatches_BatchId" FOREIGN KEY ("BatchId") REFERENCES "StockBatches" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_StockMovements_Warehouses_WarehouseId" FOREIGN KEY ("WarehouseId") REFERENCES "Warehouses" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "PurchaseReturnLines" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_PurchaseReturnLines" PRIMARY KEY,
    "ReturnId" TEXT NOT NULL,
    "LineNo" INTEGER NOT NULL,
    "ProductId" TEXT NOT NULL,
    "ProductUnitId" TEXT NOT NULL,
    "BatchId" TEXT NULL,
    "SourceInvoiceLineId" TEXT NULL,
    "ProductName" TEXT NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "BaseQuantity" INTEGER NOT NULL,
    "UnitCost" INTEGER NOT NULL,
    "DiscountKind" INTEGER NOT NULL,
    "DiscountValue" INTEGER NOT NULL,
    "DiscountAmount" INTEGER NOT NULL,
    "LineTotal" INTEGER NOT NULL,
    CONSTRAINT "FK_PurchaseReturnLines_ProductUnits_ProductUnitId" FOREIGN KEY ("ProductUnitId") REFERENCES "ProductUnits" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PurchaseReturnLines_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PurchaseReturnLines_PurchaseInvoiceLines_SourceInvoiceLineId" FOREIGN KEY ("SourceInvoiceLineId") REFERENCES "PurchaseInvoiceLines" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_PurchaseReturnLines_PurchaseReturns_ReturnId" FOREIGN KEY ("ReturnId") REFERENCES "PurchaseReturns" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_PurchaseReturnLines_StockBatches_BatchId" FOREIGN KEY ("BatchId") REFERENCES "StockBatches" ("Id") ON DELETE RESTRICT
);


CREATE TABLE "SalesReturnLines" (
    "Id" TEXT NOT NULL CONSTRAINT "PK_SalesReturnLines" PRIMARY KEY,
    "ReturnId" TEXT NOT NULL,
    "LineNo" INTEGER NOT NULL,
    "ProductId" TEXT NOT NULL,
    "ProductUnitId" TEXT NOT NULL,
    "BatchId" TEXT NULL,
    "SourceInvoiceLineId" TEXT NULL,
    "ProductName" TEXT NOT NULL,
    "Quantity" INTEGER NOT NULL,
    "BaseQuantity" INTEGER NOT NULL,
    "UnitPrice" INTEGER NOT NULL,
    "DiscountKind" INTEGER NOT NULL,
    "DiscountValue" INTEGER NOT NULL,
    "DiscountAmount" INTEGER NOT NULL,
    "LineTotal" INTEGER NOT NULL,
    CONSTRAINT "FK_SalesReturnLines_ProductUnits_ProductUnitId" FOREIGN KEY ("ProductUnitId") REFERENCES "ProductUnits" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SalesReturnLines_Products_ProductId" FOREIGN KEY ("ProductId") REFERENCES "Products" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SalesReturnLines_SalesInvoiceLines_SourceInvoiceLineId" FOREIGN KEY ("SourceInvoiceLineId") REFERENCES "SalesInvoiceLines" ("Id") ON DELETE RESTRICT,
    CONSTRAINT "FK_SalesReturnLines_SalesReturns_ReturnId" FOREIGN KEY ("ReturnId") REFERENCES "SalesReturns" ("Id") ON DELETE CASCADE,
    CONSTRAINT "FK_SalesReturnLines_StockBatches_BatchId" FOREIGN KEY ("BatchId") REFERENCES "StockBatches" ("Id") ON DELETE RESTRICT
);


CREATE INDEX "IX_AuditLogs_At" ON "AuditLogs" ("At");


CREATE INDEX "IX_AuditLogs_DocumentKind_DocumentId" ON "AuditLogs" ("DocumentKind", "DocumentId");


CREATE INDEX "IX_MessageLogs_PartyId" ON "MessageLogs" ("PartyId");


CREATE UNIQUE INDEX "IX_MessageTemplates_Key" ON "MessageTemplates" ("Key");


CREATE UNIQUE INDEX "IX_Parties_Code" ON "Parties" ("Code");


CREATE INDEX "IX_Parties_DefaultPriceListId" ON "Parties" ("DefaultPriceListId");


CREATE INDEX "IX_PartyOpeningBalances_PartyId" ON "PartyOpeningBalances" ("PartyId");


CREATE INDEX "IX_PartyPayments_Date" ON "PartyPayments" ("Date");


CREATE UNIQUE INDEX "IX_PartyPayments_Number" ON "PartyPayments" ("Number");


CREATE INDEX "IX_PartyPayments_PartyId" ON "PartyPayments" ("PartyId");


CREATE INDEX "IX_PartyPayments_PaymentMethodId" ON "PartyPayments" ("PaymentMethodId");


CREATE INDEX "IX_PartyPayments_Status" ON "PartyPayments" ("Status");


CREATE INDEX "IX_PaymentAllocations_InvoiceKind_InvoiceId" ON "PaymentAllocations" ("InvoiceKind", "InvoiceId");


CREATE INDEX "IX_PaymentAllocations_PaymentId" ON "PaymentAllocations" ("PaymentId");


CREATE INDEX "IX_ProductAliases_ProductId" ON "ProductAliases" ("ProductId");


CREATE INDEX "IX_ProductCategories_ParentId" ON "ProductCategories" ("ParentId");


CREATE INDEX "IX_Products_BaseUnitId" ON "Products" ("BaseUnitId");


CREATE INDEX "IX_Products_CategoryId" ON "Products" ("CategoryId");


CREATE UNIQUE INDEX "IX_Products_Code" ON "Products" ("Code");


CREATE UNIQUE INDEX "ux_products_barcode" ON "Products" ("Barcode") WHERE [Barcode] IS NOT NULL;


CREATE INDEX "IX_ProductUnitPrices_PriceListId" ON "ProductUnitPrices" ("PriceListId");


CREATE UNIQUE INDEX "IX_ProductUnitPrices_ProductUnitId_PriceListId" ON "ProductUnitPrices" ("ProductUnitId", "PriceListId");


CREATE INDEX "IX_ProductUnits_Barcode" ON "ProductUnits" ("Barcode") WHERE [Barcode] IS NOT NULL;


CREATE UNIQUE INDEX "IX_ProductUnits_ProductId_UnitId" ON "ProductUnits" ("ProductId", "UnitId");


CREATE INDEX "IX_ProductUnits_UnitId" ON "ProductUnits" ("UnitId");


CREATE INDEX "IX_PurchaseInvoiceLines_BatchId" ON "PurchaseInvoiceLines" ("BatchId");


CREATE INDEX "IX_PurchaseInvoiceLines_InvoiceId" ON "PurchaseInvoiceLines" ("InvoiceId");


CREATE INDEX "IX_PurchaseInvoiceLines_ProductId" ON "PurchaseInvoiceLines" ("ProductId");


CREATE INDEX "IX_PurchaseInvoiceLines_ProductUnitId" ON "PurchaseInvoiceLines" ("ProductUnitId");


CREATE INDEX "IX_PurchaseInvoices_Date" ON "PurchaseInvoices" ("Date");


CREATE UNIQUE INDEX "IX_PurchaseInvoices_Number" ON "PurchaseInvoices" ("Number");


CREATE INDEX "IX_PurchaseInvoices_Status" ON "PurchaseInvoices" ("Status");


CREATE INDEX "IX_PurchaseInvoices_SupplierId" ON "PurchaseInvoices" ("SupplierId");


CREATE INDEX "IX_PurchaseInvoices_WarehouseId" ON "PurchaseInvoices" ("WarehouseId");


CREATE INDEX "IX_PurchaseReturnLines_BatchId" ON "PurchaseReturnLines" ("BatchId");


CREATE INDEX "IX_PurchaseReturnLines_ProductId" ON "PurchaseReturnLines" ("ProductId");


CREATE INDEX "IX_PurchaseReturnLines_ProductUnitId" ON "PurchaseReturnLines" ("ProductUnitId");


CREATE INDEX "IX_PurchaseReturnLines_ReturnId" ON "PurchaseReturnLines" ("ReturnId");


CREATE INDEX "IX_PurchaseReturnLines_SourceInvoiceLineId" ON "PurchaseReturnLines" ("SourceInvoiceLineId");


CREATE INDEX "IX_PurchaseReturns_Date" ON "PurchaseReturns" ("Date");


CREATE UNIQUE INDEX "IX_PurchaseReturns_Number" ON "PurchaseReturns" ("Number");


CREATE INDEX "IX_PurchaseReturns_PurchaseInvoiceId" ON "PurchaseReturns" ("PurchaseInvoiceId");


CREATE INDEX "IX_PurchaseReturns_Status" ON "PurchaseReturns" ("Status");


CREATE INDEX "IX_PurchaseReturns_SupplierId" ON "PurchaseReturns" ("SupplierId");


CREATE INDEX "IX_PurchaseReturns_WarehouseId" ON "PurchaseReturns" ("WarehouseId");


CREATE INDEX "IX_Reminders_DueDate" ON "Reminders" ("DueDate");


CREATE INDEX "IX_SalesInvoiceLines_BatchId" ON "SalesInvoiceLines" ("BatchId");


CREATE INDEX "IX_SalesInvoiceLines_InvoiceId" ON "SalesInvoiceLines" ("InvoiceId");


CREATE INDEX "IX_SalesInvoiceLines_ProductId" ON "SalesInvoiceLines" ("ProductId");


CREATE INDEX "IX_SalesInvoiceLines_ProductUnitId" ON "SalesInvoiceLines" ("ProductUnitId");


CREATE INDEX "IX_SalesInvoices_CustomerId" ON "SalesInvoices" ("CustomerId");


CREATE INDEX "IX_SalesInvoices_Date" ON "SalesInvoices" ("Date");


CREATE UNIQUE INDEX "IX_SalesInvoices_Number" ON "SalesInvoices" ("Number");


CREATE INDEX "IX_SalesInvoices_PriceListId" ON "SalesInvoices" ("PriceListId");


CREATE INDEX "IX_SalesInvoices_Status" ON "SalesInvoices" ("Status");


CREATE INDEX "IX_SalesInvoices_WarehouseId" ON "SalesInvoices" ("WarehouseId");


CREATE INDEX "IX_SalesReturnLines_BatchId" ON "SalesReturnLines" ("BatchId");


CREATE INDEX "IX_SalesReturnLines_ProductId" ON "SalesReturnLines" ("ProductId");


CREATE INDEX "IX_SalesReturnLines_ProductUnitId" ON "SalesReturnLines" ("ProductUnitId");


CREATE INDEX "IX_SalesReturnLines_ReturnId" ON "SalesReturnLines" ("ReturnId");


CREATE INDEX "IX_SalesReturnLines_SourceInvoiceLineId" ON "SalesReturnLines" ("SourceInvoiceLineId");


CREATE INDEX "IX_SalesReturns_CustomerId" ON "SalesReturns" ("CustomerId");


CREATE INDEX "IX_SalesReturns_Date" ON "SalesReturns" ("Date");


CREATE UNIQUE INDEX "IX_SalesReturns_Number" ON "SalesReturns" ("Number");


CREATE INDEX "IX_SalesReturns_SalesInvoiceId" ON "SalesReturns" ("SalesInvoiceId");


CREATE INDEX "IX_SalesReturns_Status" ON "SalesReturns" ("Status");


CREATE INDEX "IX_SalesReturns_WarehouseId" ON "SalesReturns" ("WarehouseId");


CREATE UNIQUE INDEX "IX_StockBatches_ProductId_BatchNo" ON "StockBatches" ("ProductId", "BatchNo");


CREATE INDEX "IX_StockMovements_BatchId" ON "StockMovements" ("BatchId");


CREATE INDEX "IX_StockMovements_ProductId_WarehouseId_Date" ON "StockMovements" ("ProductId", "WarehouseId", "Date");


CREATE INDEX "IX_StockMovements_SourceDocType_SourceDocId" ON "StockMovements" ("SourceDocType", "SourceDocId");


CREATE INDEX "IX_StockMovements_WarehouseId" ON "StockMovements" ("WarehouseId");



