-- Нова колона за група на зграда (збирна фактура, 1–4)
IF COL_LENGTH('dbo.Buildings', 'BuildingGroup') IS NULL
BEGIN
    ALTER TABLE dbo.Buildings ADD BuildingGroup int NULL;
END
GO

-- EF да знае дека миграцијата е применета (само ако ја додаваш колоната рачно)
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId = '20261129130000_BuildingGroup')
BEGIN
    INSERT INTO dbo.__EFMigrationsHistory (MigrationId, ProductVersion)
    VALUES ('20261129130000_BuildingGroup', '8.0.7');
END
GO
