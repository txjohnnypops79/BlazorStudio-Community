-- Run only against a new, disposable StudioStockTutorial database.
-- This teaching script creates one table. Use reviewed migrations for an evolving application.
IF DB_NAME() <> N'StudioStockTutorial' THROW 50000, 'Select StudioStockTutorial before running this script.', 1;
IF OBJECT_ID(N'dbo.Stock', N'U') IS NOT NULL THROW 50001, 'Stock already exists; no changes made.', 1;
CREATE TABLE dbo.Stock (
    Id int IDENTITY(1,1) NOT NULL PRIMARY KEY,
    Sku nvarchar(40) NOT NULL,
    Name nvarchar(100) NOT NULL,
    Quantity int NOT NULL CHECK (Quantity >= 0 AND Quantity <= 1000000)
);
INSERT INTO dbo.Stock(Sku, Name, Quantity) VALUES(N'BOLT-001', N'Steel bolt', 12);
