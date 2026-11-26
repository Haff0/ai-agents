-- FOR THE USER ONLY (DBA). AI agents must never run this script.
-- Creates a login that can read and nothing else. Run in SSMS with SQLCMD mode, once per server,
-- then repeat the database part for every database named in the connect file.
-- Type a strong password below before running; do not save the file with the password in it.
:setvar RoLogin ai_readonly
:setvar RoPassword "<type-a-strong-password>"
:setvar RoDatabase "<database-name>"

USE [master];
IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name = N'$(RoLogin)')
    CREATE LOGIN [$(RoLogin)] WITH PASSWORD = N'$(RoPassword)', CHECK_POLICY = ON;
-- Lets the tail filter read the transaction DMVs.
GRANT VIEW SERVER STATE TO [$(RoLogin)];
GO

USE [$(RoDatabase)];
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE name = N'$(RoLogin)')
    CREATE USER [$(RoLogin)] FOR LOGIN [$(RoLogin)];
ALTER ROLE db_datareader ADD MEMBER [$(RoLogin)];
ALTER ROLE db_denydatawriter ADD MEMBER [$(RoLogin)];
GRANT VIEW DEFINITION TO [$(RoLogin)];
GO
