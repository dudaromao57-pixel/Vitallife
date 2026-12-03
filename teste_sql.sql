USE VitalLife;
GO
SET XACT_ABORT ON;
BEGIN TRANSACTION;
DECLARE @u uniqueidentifier=NEWID();
INSERT dbo.Usuarios(Id,Nome,Sobrenome,Email,Telefone,DataNascimento,Sexo,SenhaHash,SenhaSalt)
VALUES(@u,N'Ana',N'Teste',CONCAT(@u,'@example.invalid'),'11900000001','1990-01-01','F',REPLICATE('0',64),REPLICATE('0',32));
EXEC dbo.sp_SalvarRegistroDiario @u,'2026-12-03',2,8,N'Feliz';
EXEC dbo.sp_SalvarRegistroDiario @u,'2026-12-03',3,7,N'Feliz';
IF (SELECT COUNT(*) FROM dbo.RegistrosDiarios WHERE UsuarioId=@u)<>1 THROW 50001,'Duplicidade',1;
IF NOT EXISTS(SELECT 1 FROM dbo.RegistrosDiarios WHERE UsuarioId=@u AND AguaLitros=3) THROW 50002,'Atualização falhou',1;
UPDATE dbo.Usuarios SET SenhaHash=REPLICATE('1',64) WHERE Id=@u;
IF NOT EXISTS(SELECT 1 FROM dbo.LogSeguranca WHERE Tipo='credenciais_alteradas' AND Detalhe=CONVERT(nvarchar(36),@u)) THROW 50003,'Auditoria falhou',1;
ROLLBACK;
PRINT 'Verificações SQL aprovadas';
