# Vital Life — revisão para publicação acadêmica

Base: vital-life-completo.zip enviado pela equipe. Interface original e rotas de integração preservadas. API ASP.NET Core 8, SQL Server, oito tabelas, duas procedures, duas triggers e uma view. Não é produto clínico nem ambiente de produção. Use exclusivamente dados fictícios.

## Executar no Windows
1. Instale .NET 8 SDK e SQL Server Express. Confirme a instância SQLEXPRESS.
2. Extraia o ZIP. Abra o terminal na pasta api/VitalLife.Api.
3. Confira a connection string em appsettings.json. Use um banco novo e descartável: esta revisão não migra credenciais antigas (100 mil iterações ou TOTP em texto claro). Não apague bancos existentes. Se já existir VitalLife, use outra instância descartável.
4. Execute `dotnet restore` e `dotnet build`, depois `dotnet run`. O script banco/VitalLife.sql é executado na inicialização se autorizado. Abra http://localhost:5080. Verifique /api/saude.
5. Cadastre dois usuários fictícios com senhas de pelo menos 15 caracteres. Teste login, perfil, rotina, lembretes, TOTP, isolamento entre contas, logout e troca de senha (que invalida sessões; entre novamente). Recuperação está desativada deliberadamente até existir comprovação de identidade segura.
6. Preserve as chaves do ASP.NET Data Protection do usuário que executa a API; perder as chaves impede leitura dos segredos TOTP. Para implantação real, configure HTTPS, armazenamento protegido de chaves e credenciais, e origens CORS explicitamente autorizadas. Não publique segredos ou dados reais.

## GitHub Pages
Envie o conteúdo extraído para a raiz do repositório, mantendo o histórico. O site estático opera em modo demonstração em memória, sem persistência após recarregar. A API não é executada pelo Pages. O site servido pela API usa a mesma origem. Manifesto e service worker armazenam somente a página pública e ícones; instalação/offline ainda precisam ser testados. Recursos externos como VLibras podem depender de internet.

## Testes
`node testes/imc.cjs` verifica as funções reais do HTML e sintaxe dos scripts. `node --check sw.js` verifica sintaxe do worker. O roteiro SQL em testes/teste_sql.sql deve ser executado em banco descartável após criar o esquema. C# e SQL Server não foram executados neste ambiente. Não há comprovação de integração real, segurança completa, acessibilidade integral ou desempenho do servidor.

## Mobile e PIM
referencia-mobile contém os trechos MAUI recuperados dos apêndices anteriores, não uma aplicação compilável nem integrada às novas rotas. A interface responsiva/PWA é a implementação web atual. Atualize o PIM para refletir .NET 8, API em projeto único, tokens de sessão, oito tabelas, duas procedures, duas triggers, uma view, recuperação desativada e modo demonstração em memória. O PDF não foi alterado nesta entrega.
