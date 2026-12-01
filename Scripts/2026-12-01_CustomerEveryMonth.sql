-- Нова колона: фактура секој месец (Креирај збирна за фирми)
IF COL_LENGTH('dbo.Customers', 'EveryMonth') IS NULL
BEGIN
    ALTER TABLE dbo.Customers ADD EveryMonth bit NOT NULL CONSTRAINT DF_Customers_EveryMonth DEFAULT (0);
END
GO

-- EF да знае дека миграцијата е применета (само ако ја додаваш колоната рачно)
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId = '20261201220000_CustomerEveryMonth')
BEGIN
    INSERT INTO dbo.__EFMigrationsHistory (MigrationId, ProductVersion)
    VALUES ('20261201220000_CustomerEveryMonth', '8.0.7');
END
GO
