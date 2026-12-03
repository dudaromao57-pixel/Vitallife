/* =====================================================================
   VITAL LIFE — BANCO DE DADOS (SQL Server)
   ---------------------------------------------------------------------
   Cria o banco "VitalLife", as tabelas, chaves, índices, a procedure e a
   view usadas pela API em C# (pasta api/VitalLife.Api).

   Como executar:
     - SQL Server Management Studio (SSMS): abra este arquivo e clique em
       "Executar" (F5); ou
     - Prompt de comando:
         sqlcmd -S localhost\SQLEXPRESS -E -i banco\VitalLife.sql

   O script pode ser executado mais de uma vez: ele só cria o que ainda
   não existe. A API também consegue executá-lo sozinha ao iniciar
   (opção "CriarBancoAutomaticamente" no appsettings.json).

   Requer SQL Server 2016 SP1 ou mais novo (inclui o Express gratuito).
   ===================================================================== */

IF DB_ID(N'VitalLife') IS NULL
    CREATE DATABASE VitalLife;
GO

USE VitalLife;
GO

/* ---------------------------------------------------------------------
   1. USUÁRIOS
   A senha NUNCA é gravada: guardamos só o hash PBKDF2-SHA256 + sal.
   A Palavra Chave (recuperação de senha) também é guardada como hash.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Usuarios', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Usuarios (
        Id                      UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Usuarios PRIMARY KEY,
        Nome                    NVARCHAR(60)     NOT NULL,
        Sobrenome               NVARCHAR(60)     NOT NULL,
        Email                   NVARCHAR(120)    NOT NULL,
        Telefone                VARCHAR(11)      NOT NULL,
        DataNascimento          DATE             NOT NULL,
        Sexo                    CHAR(1)          NOT NULL,
        SenhaHash               CHAR(64)         NOT NULL,
        SenhaSalt               CHAR(32)         NOT NULL,
        PalavraChaveHash        CHAR(64)         NULL,
        PalavraChaveSalt        CHAR(32)         NULL,
        DoisFatoresAtivo        BIT              NOT NULL CONSTRAINT DF_Usuarios_2FA DEFAULT (0),
        DoisFatoresSegredo      NVARCHAR(1024)   NULL,
        DoisFatoresUltimoPasso  BIGINT           NULL,
        CriadoEm                DATETIME2(0)     NOT NULL CONSTRAINT DF_Usuarios_CriadoEm DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT UQ_Usuarios_Email    UNIQUE (Email),
        CONSTRAINT UQ_Usuarios_Telefone UNIQUE (Telefone),
        CONSTRAINT CK_Usuarios_Sexo     CHECK (Sexo IN ('M', 'F')),
        CONSTRAINT CK_Usuarios_Telefone CHECK (LEN(Telefone) BETWEEN 10 AND 11)
    );
END
GO

/* ---------------------------------------------------------------------
   2. SESSÕES
   Tokens de acesso. Guardamos só o hash SHA-256 do token.
   Tipo: 'sessao' (logado), '2fa' (aguardando código) e 'recuperacao'
   (troca de senha pela Palavra Chave).
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Sessoes', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Sessoes (
        TokenHash   CHAR(64)         NOT NULL CONSTRAINT PK_Sessoes PRIMARY KEY,
        UsuarioId   UNIQUEIDENTIFIER NOT NULL,
        Tipo        VARCHAR(12)      NOT NULL,
        CriadoEm    DATETIME2(0)     NOT NULL CONSTRAINT DF_Sessoes_CriadoEm DEFAULT (SYSUTCDATETIME()),
        ExpiraEm    DATETIME2(0)     NOT NULL,
        CONSTRAINT FK_Sessoes_Usuarios FOREIGN KEY (UsuarioId) REFERENCES dbo.Usuarios (Id) ON DELETE CASCADE,
        CONSTRAINT CK_Sessoes_Tipo CHECK (Tipo IN ('sessao', '2fa', 'recuperacao'))
    );
    CREATE INDEX IX_Sessoes_Usuario ON dbo.Sessoes (UsuarioId);
END
GO

/* ---------------------------------------------------------------------
   3. TENTATIVAS DE LOGIN (anti força-bruta)
   Após 5 erros, o acesso daquele e-mail/telefone fica bloqueado 5 min.
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.TentativasLogin', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.TentativasLogin (
        Identificador  NVARCHAR(120) NOT NULL CONSTRAINT PK_TentativasLogin PRIMARY KEY,
        Falhas         INT           NOT NULL CONSTRAINT DF_Tentativas_Falhas DEFAULT (0),
        BloqueadoAte   DATETIME2(0)  NULL,
        AtualizadoEm   DATETIME2(0)  NOT NULL CONSTRAINT DF_Tentativas_Atualizado DEFAULT (SYSUTCDATETIME())
    );
END
GO

/* ---------------------------------------------------------------------
   4. PERFIL DE SAÚDE (1 por usuário)
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Perfis', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Perfis (
        UsuarioId     UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Perfis PRIMARY KEY,
        PesoKg        DECIMAL(5, 2)    NOT NULL,
        AlturaCm      DECIMAL(5, 1)    NOT NULL,
        Fumante       BIT              NOT NULL CONSTRAINT DF_Perfis_Fumante DEFAULT (0),
        AtualizadoEm  DATETIME2(0)     NOT NULL CONSTRAINT DF_Perfis_Atualizado DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Perfis_Usuarios FOREIGN KEY (UsuarioId) REFERENCES dbo.Usuarios (Id) ON DELETE CASCADE,
        CONSTRAINT CK_Perfis_Peso   CHECK (PesoKg BETWEEN 20 AND 400),
        CONSTRAINT CK_Perfis_Altura CHECK (AlturaCm BETWEEN 50 AND 260)
    );
END
GO

/* ---------------------------------------------------------------------
   5. REGISTROS DIÁRIOS (água, sono e humor — 1 linha por usuário por dia)
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.RegistrosDiarios', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.RegistrosDiarios (
        UsuarioId     UNIQUEIDENTIFIER NOT NULL,
        Data          DATE             NOT NULL,
        AguaLitros    DECIMAL(4, 2)    NULL,
        HorasSono     DECIMAL(4, 1)    NULL,
        Humor         NVARCHAR(20)     NULL,
        AtualizadoEm  DATETIME2(0)     NOT NULL CONSTRAINT DF_Registros_Atualizado DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT PK_RegistrosDiarios PRIMARY KEY (UsuarioId, Data),
        CONSTRAINT FK_Registros_Usuarios FOREIGN KEY (UsuarioId) REFERENCES dbo.Usuarios (Id) ON DELETE CASCADE,
        CONSTRAINT CK_Registros_Agua  CHECK (AguaLitros IS NULL OR AguaLitros BETWEEN 0 AND 20),
        CONSTRAINT CK_Registros_Sono  CHECK (HorasSono  IS NULL OR HorasSono  BETWEEN 0 AND 24)
    );
END
GO

/* ---------------------------------------------------------------------
   6. LEMBRETES DE EXAMES
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Lembretes', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Lembretes (
        Id            UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Lembretes PRIMARY KEY,
        UsuarioId     UNIQUEIDENTIFIER NOT NULL,
        NomeExame     NVARCHAR(120)    NOT NULL,
        DataSugerida  DATE             NOT NULL,
        Status        VARCHAR(12)      NOT NULL CONSTRAINT DF_Lembretes_Status DEFAULT ('pendente'),
        CriadoEm      DATETIME2(0)     NOT NULL CONSTRAINT DF_Lembretes_CriadoEm DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Lembretes_Usuarios FOREIGN KEY (UsuarioId) REFERENCES dbo.Usuarios (Id) ON DELETE CASCADE,
        CONSTRAINT CK_Lembretes_Status CHECK (Status IN ('pendente', 'concluido', 'ignorado'))
    );
    CREATE INDEX IX_Lembretes_Usuario_Data ON dbo.Lembretes (UsuarioId, DataSugerida);
END
GO

/* ---------------------------------------------------------------------
   7. TRIAGENS (resultado completo guardado em JSON)
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.Triagens', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.Triagens (
        Id                     UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_Triagens PRIMARY KEY,
        UsuarioId              UNIQUEIDENTIFIER NOT NULL,
        EspecialistaPrincipal  NVARCHAR(60)     NOT NULL,
        NivelAlerta            VARCHAR(10)      NOT NULL,
        RespostasJson          NVARCHAR(MAX)    NOT NULL,
        ResultadoJson          NVARCHAR(MAX)    NOT NULL,
        CriadoEm               DATETIME2(0)     NOT NULL CONSTRAINT DF_Triagens_CriadoEm DEFAULT (SYSUTCDATETIME()),
        CONSTRAINT FK_Triagens_Usuarios FOREIGN KEY (UsuarioId) REFERENCES dbo.Usuarios (Id) ON DELETE CASCADE,
        CONSTRAINT CK_Triagens_Nivel     CHECK (NivelAlerta IN ('leve', 'moderado', 'urgente')),
        CONSTRAINT CK_Triagens_Respostas CHECK (ISJSON(RespostasJson) = 1),
        CONSTRAINT CK_Triagens_Resultado CHECK (ISJSON(ResultadoJson) = 1)
    );
    CREATE INDEX IX_Triagens_Usuario_Data ON dbo.Triagens (UsuarioId, CriadoEm DESC);
END
GO

/* ---------------------------------------------------------------------
   8. LOG DE SEGURANÇA (bloqueios, logins, 2FA ativada/desativada...)
   --------------------------------------------------------------------- */
IF OBJECT_ID(N'dbo.LogSeguranca', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.LogSeguranca (
        Id        BIGINT IDENTITY(1, 1) NOT NULL CONSTRAINT PK_LogSeguranca PRIMARY KEY,
        Tipo      VARCHAR(40)    NOT NULL,
        Detalhe   NVARCHAR(200)  NULL,
        Ip        VARCHAR(45)    NULL,
        CriadoEm  DATETIME2(0)   NOT NULL CONSTRAINT DF_Log_CriadoEm DEFAULT (SYSUTCDATETIME())
    );
    CREATE INDEX IX_LogSeguranca_Data ON dbo.LogSeguranca (CriadoEm DESC);
END
GO

/* ---------------------------------------------------------------------
   9. PROCEDURE: grava água/sono/humor do dia (cria ou atualiza)
   --------------------------------------------------------------------- */
CREATE OR ALTER PROCEDURE dbo.sp_SalvarRegistroDiario
    @UsuarioId   UNIQUEIDENTIFIER,
    @Data        DATE,
    @AguaLitros  DECIMAL(4, 2) = NULL,
    @HorasSono   DECIMAL(4, 1) = NULL,
    @Humor       NVARCHAR(20)  = NULL
AS
BEGIN
    SET NOCOUNT ON;

    SET XACT_ABORT ON;
    BEGIN TRANSACTION;
    UPDATE dbo.RegistrosDiarios WITH (UPDLOCK, HOLDLOCK)
       SET AguaLitros   = @AguaLitros,
           HorasSono    = @HorasSono,
           Humor        = @Humor,
           AtualizadoEm = SYSUTCDATETIME()
     WHERE UsuarioId = @UsuarioId AND Data = @Data;

    IF @@ROWCOUNT = 0
        INSERT INTO dbo.RegistrosDiarios (UsuarioId, Data, AguaLitros, HorasSono, Humor)
        VALUES (@UsuarioId, @Data, @AguaLitros, @HorasSono, @Humor);
    COMMIT;
END
GO

/* ---------------------------------------------------------------------
   10. VIEW: resumo de cada usuário (bom para relatórios e apresentação)
   --------------------------------------------------------------------- */
CREATE OR ALTER VIEW dbo.vw_ResumoUsuarios
AS
SELECT
    u.Id,
    u.Nome + N' ' + u.Sobrenome                                     AS NomeCompleto,
    u.Email,
    u.Sexo,
    DATEDIFF(YEAR, u.DataNascimento, CAST(SYSUTCDATETIME() AS DATE))
      - CASE WHEN DATEADD(YEAR, DATEDIFF(YEAR, u.DataNascimento, CAST(SYSUTCDATETIME() AS DATE)), u.DataNascimento)
                  > CAST(SYSUTCDATETIME() AS DATE) THEN 1 ELSE 0 END AS Idade,
    p.PesoKg,
    p.AlturaCm,
    CAST(p.PesoKg / POWER(p.AlturaCm / 100.0, 2) AS DECIMAL(5, 1))    AS IMC,
    u.DoisFatoresAtivo,
    (SELECT COUNT(*) FROM dbo.Lembretes l WHERE l.UsuarioId = u.Id AND l.Status = 'pendente') AS ExamesPendentes,
    (SELECT COUNT(*) FROM dbo.Triagens  t WHERE t.UsuarioId = u.Id)                           AS TotalTriagens,
    u.CriadoEm
FROM dbo.Usuarios u
LEFT JOIN dbo.Perfis p ON p.UsuarioId = u.Id;
GO

/* =====================================================================
   CONSULTAS DE EXEMPLO (para conferir os dados no SSMS)
   Selecione uma consulta e pressione F5 para executar só ela.
   =====================================================================

-- Todos os usuários com IMC e exames pendentes
SELECT * FROM dbo.vw_ResumoUsuarios ORDER BY CriadoEm DESC;

-- Lembretes pendentes nos próximos 30 dias
SELECT u.Nome, l.NomeExame, l.DataSugerida
FROM dbo.Lembretes l
JOIN dbo.Usuarios  u ON u.Id = l.UsuarioId
WHERE l.Status = 'pendente'
  AND l.DataSugerida <= DATEADD(DAY, 30, CAST(SYSUTCDATETIME() AS DATE))
ORDER BY l.DataSugerida;

-- Especialistas mais indicados pela triagem
SELECT EspecialistaPrincipal, COUNT(*) AS Quantidade
FROM dbo.Triagens
GROUP BY EspecialistaPrincipal
ORDER BY Quantidade DESC;

-- Média de água e sono dos últimos 7 dias
SELECT u.Nome, AVG(r.AguaLitros) AS MediaAgua, AVG(r.HorasSono) AS MediaSono
FROM dbo.RegistrosDiarios r
JOIN dbo.Usuarios u ON u.Id = r.UsuarioId
WHERE r.Data >= DATEADD(DAY, -7, CAST(SYSUTCDATETIME() AS DATE))
GROUP BY u.Nome;

-- Últimos eventos de segurança
SELECT TOP (50) * FROM dbo.LogSeguranca ORDER BY CriadoEm DESC;

   ===================================================================== */

GO
-- Migração: segredos antigos em texto claro não são aceitos pela nova API.
ALTER TABLE dbo.Usuarios ALTER COLUMN DoisFatoresSegredo NVARCHAR(1024) NULL;
GO
CREATE OR ALTER TRIGGER dbo.trg_Perfis_Atualizacao ON dbo.Perfis AFTER UPDATE AS
BEGIN
 SET NOCOUNT ON;
 IF TRIGGER_NESTLEVEL() > 1 RETURN;
 UPDATE p SET AtualizadoEm = SYSUTCDATETIME() FROM dbo.Perfis p JOIN inserted i ON p.UsuarioId=i.UsuarioId;
END;
GO
CREATE OR ALTER TRIGGER dbo.trg_Usuarios_Credenciais ON dbo.Usuarios AFTER UPDATE AS
BEGIN
 SET NOCOUNT ON;
 IF UPDATE(SenhaHash) OR UPDATE(DoisFatoresAtivo)
 INSERT dbo.LogSeguranca(Tipo,Detalhe) SELECT 'credenciais_alteradas', CONVERT(nvarchar(36),i.Id) FROM inserted i;
END;
GO
CREATE OR ALTER PROCEDURE dbo.sp_LimparSessoesExpiradas AS
BEGIN
 SET NOCOUNT ON;
 DELETE dbo.Sessoes WHERE ExpiraEm <= SYSUTCDATETIME();
END;
GO
