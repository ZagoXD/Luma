# Luma

A Luma é uma assistente de WhatsApp para acompanhamento de ciclo menstrual e gravidez. Ela ajuda usuárias a registrar menstruação, sintomas, humor, relação sexual, dados de gravidez, calendário e lembretes, com conversa acolhedora, validações de assinatura e limites claros de segurança.

Ela não faz diagnósticos, não confirma gravidez, não substitui orientação médica e orienta buscar um profissional de saúde quando o assunto envolve risco.

## Estado Atual

Atualização de 22/11/2026: [uso seguro, cotas e custo](specs/uso-seguro-mensagens-e-custos.md)
e [preparação fiscal](specs/preparacao-fiscal.md). A emissão de notas permanece desativada.

### Hospedagem e deploy

A implantação AWS usa dev e produção isolados em Docker, com PostgreSQL/pgvector e Redis próprios, segredos no AWS Secrets Manager, acesso HTTPS pelo Cloudflare Tunnel e backups privados. O CI da `main` libera o deploy automático de dev; produção é promovida manualmente com as mesmas imagens validadas.

Com a AWS pausada, a execução manual de `Deploy AWS` aceita `stage_only=true` e um SHA explícito. Ela prepara o canal assinado sem ligar instâncias nem declarar validação de saúde. Para produção, exige CI aprovado e os mesmos artefatos do canal assinado de dev. O atualizador instala a versão após a próxima inicialização; a validação em execução continua pendente até esse momento.

Consulte [Operação e migração AWS](specs/deploy-aws-luma.md) para arquitetura, custos do plano FREE, deploy, rollback, retorno ao computador e credenciais pendentes. A branch `backup/local-cloudflared` preserva o ambiente local; seus volumes permanecem no computador.

O SEO técnico, os ícones e a separação de indexação entre produção/dev estão em [SEO e indexação](specs/seo-e-indexacao.md). A verificação do domínio e a solicitação de indexação no Google Search Console dependem do responsável.

Implementado:

- Bot WhatsApp via Twilio.
- API em ASP.NET Core 10 LTS, com EF Core/Npgsql 10.
- Web em Next.js.
- PostgreSQL.
- Redis para rate limit, deduplicação, cooldown e locks.
- OpenAI como motor de IA, tools e respostas humanizadas.
- ElevenLabs para transcrição de áudio no WhatsApp.
- Mercado Pago com Checkout Bricks.
- Cadastro web com JWT de dez minutos, refresh de trinta dias, cookies HttpOnly e sessões revogáveis.
- Limites persistentes no backend para autenticação, recuperação e envio de códigos.
- Checkbox de consentimento LGPD no cadastro web.
- Perfil da usuária.
- Validação de assinatura antes de responder no WhatsApp.
- Planos Básico e Essencial.
- Bloqueio de recursos premium para plano Básico.
- Cadastro inicial pelo WhatsApp.
- Fluxo menstrual completo.
- Registro de relação sexual.
- Fluxo de gravidez.
- Respostas sobre desenvolvimento do bebê por semana.
- Geração opcional de imagem educativa do bebê com OpenAI Images + Cloudflare R2.
- Calendário visual mensal na web.
- Pedido de calendário pelo WhatsApp com link direto para o mês solicitado.
- Guardrails médicos.
- Bloqueio defensivo de grupos.
- Recusa local de anexos, contatos e localização, sem enviar esses arquivos à IA.
- Até três registros explícitos por mensagem, com validação e transação no backend.
- Cotas persistentes e simultâneas de IA: Básico 10/dia e 150/mês; Essencial 20/dia e 300/mês. Painel com barras, contadores e horários de renovação. Menu de registros disponível após a cota de IA.
- Menu `registrar` sem IA para registros, correção da última menstruação e notificações.
- Essencial: áudio de até 60 segundos, 10 minutos/mês e duas solicitações de imagem/mês.
- Consumo no perfil e contabilização técnica de chamadas sem guardar texto de saúde nesse ledger.
- Pendências fiscais idempotentes para pagamentos aprovados, sem emissão automática.
- Estrutura de notificações do plano Essencial.
- Criptografia de dados reais da usuária em repouso, com AES-GCM e hashes HMAC para busca.

Pendências externas para encerrar esta etapa:

- Aprovação do Sender alfanumérico da Twilio, ainda em análise.
- Confirmação do reembolso integral no Mercado Pago: o teste de sandbox retornou HTTP 401 e depende da autorização do provedor.

O responsável confirmou testes básicos de assinaturas, conversas, e-mails, aceites e SMS, e revisou os termos e a privacidade em 19/11/2026. Isso registra sua aprovação, não uma certificação jurídica ou médica. A próxima etapa é a homologação controlada com pessoas reais. Restauração periódica de backups, monitoramento, validação de áudio/imagens com os provedores reais e rotação planejada de segredos continuam como rotinas de operação, não como testes pagos realizados automaticamente nesta entrega.

Consulte [Sessões e segurança de produção](specs/seguranca-producao-dotnet10.md). Após a migração de sessões, é necessário entrar novamente; planos e registros não são apagados.

## Planos

Pagamentos usam **Mercado Pago Checkout Bricks, somente cartão de crédito**. O anual é cobrado à vista. Desativar a renovação mantém o período pago; cancelar imediatamente encerra o acesso. O arrependimento de sete dias tem fluxo próprio de reembolso integral, com solicitação durável e idempotência. Consulte [Pagamentos e operação](specs/pagamentos-mercadopago.md).

O cadastro exige os termos e consentimento específico de dados sensíveis, com registro de versão e data. Termos e privacidade estão em `/termos` e `/privacidade`. O perfil oferece Configurações da conta, arrependimento e exclusão confirmada por senha. A exclusão interrompe cobranças antes de eliminar os dados pessoais; falhas externas ficam pendentes para retentativa. O ledger financeiro mínimo permanece sem os contatos e dados de saúde.

A divulgação em `https://espera.ia-luma.com.br` usa Cloudflare Pages e D1, independentes da AWS, com a landing atual e sem rotas de autenticação ou compra. A lista permite escolher e-mail, WhatsApp ou ambos, com dois aceites separados: Termos/leitura da Política e autorização específica de contato sobre o lançamento. Contatos, canais e evidências dos aceites são criptografados antes de persistir. Veja [Lista de espera e ciclo de vida da conta](specs/conta-privacidade-e-lista-de-espera.md). A Vercel anterior não foi alterada. A AWS não é pausada automaticamente.

Notificações e armazenamento de imagens estão descritos em [Notificações e R2](specs/notificacoes-r2-operacao.md), incluindo templates, retentativas, fusos, callbacks de entrega e limpeza automática no bucket.

### Básico

- Libera conversa por texto no WhatsApp.
- Registro de menstruação, sintomas, humor e relação sexual.
- Histórico e calendário visual do ciclo.
- Previsões estimadas de menstruação.

### Essencial

- Tudo do Básico.
- Mensagens por áudio no WhatsApp.
- Notificações automáticas e lembretes.
- Imagens educativas do bebê e outros recursos visuais.

Quando uma usuária do Básico tenta usar áudio, imagens ou notificações, o backend bloqueia e envia uma mensagem com link para upgrade no painel.

## Arquitetura

```txt
Usuária no WhatsApp
  -> Twilio
  -> API Luma
  -> Redis para rate limit, dedupe e locks
  -> PostgreSQL para dados autoritativos
  -> OpenAI para interpretação, tools, resposta e imagem opcional
  -> ElevenLabs para transcrição de áudio, quando plano Essencial
  -> Cloudflare R2 para mídia temporária
  -> Twilio responde no WhatsApp
```

Web:

```txt
Next.js
  -> API Luma
  -> Checkout Bricks
  -> Mercado Pago Assinaturas
  -> PostgreSQL
```

## Segurança e Privacidade

A API criptografa dados reais sensíveis antes de salvar no banco:

- e-mail;
- CPF;
- nome;
- telefone;
- nome/apelido da usuária no WhatsApp;
- telefone em assinaturas;
- metadados de eventos;
- payloads de intenções pendentes;
- corpo de mensagens, caso o armazenamento seja habilitado;
- método contraceptivo;
- dados de conversas bloqueadas.

Busca por e-mail, CPF e telefone é feita por hashes HMAC (`EmailHash`, `CpfHash`, `PhoneHash`), sem consultar o valor real em claro.

Datas operacionais continuam em colunas próprias para manter calendário, notificações e cálculos funcionando. A criptografia de datas exatas pode ser uma próxima etapa usando índices cegos por mês/dia.

## Estrutura

```txt
Luma/
  specs/
    documentação de produto, stack, roadmap e integrações
  whatsapp-app/
    API ASP.NET Core, testes, Docker Compose, Postgres e Redis locais
  web/
    aplicação Next.js
```

## Subir Localmente

1. Copie os arquivos de ambiente:

```powershell
Copy-Item whatsapp-app/.env.example whatsapp-app/.env
Copy-Item web/.env.example web/.env
```

2. Configure pelo menos:

```env
OPENAI_API_KEY=
MERCADOPAGO_PUBLIC_KEY=
MERCADOPAGO_ACCESS_TOKEN=
MERCADOPAGO_WEBHOOK_SECRET=
```

3. Configure privacidade:

```env
PRIVACY_ENCRYPTION_ENABLED=true
PRIVACY_ENCRYPTION_KEY=base64_com_32_bytes
PRIVACY_LOOKUP_PEPPER=outro_base64_com_32_bytes
PRIVACY_ACTIVE_KEY_ID=local-dev
```

4. Para áudio no WhatsApp, configure:

```env
ELEVENLABS_API_KEY=
ELEVENLABS_BASE_URL=https://api.elevenlabs.io/v1
ELEVENLABS_SPEECH_TO_TEXT_MODEL=scribe_v2
ELEVENLABS_LANGUAGE_CODE=pt
```

5. Para geração de imagens do bebê, configure também:

```env
OPENAI_IMAGE_MODEL=gpt-image-1
R2_ACCESS_KEY_ID=
R2_SECRET_ACCESS_KEY=
R2_PUBLIC_BASE_URL=https://pub-7621f98d02d741da84d6fd1b054da6d5.r2.dev
```

6. Suba os serviços:

```powershell
cd whatsapp-app
docker compose up -d --build
```

URLs locais:

- Web: `http://localhost:3000`
- API: `http://localhost:5050`
- Health: `http://localhost:5050/health`
- Postgres: `localhost:5433`
- Redis: `localhost:6379`

## Testes

Backend:

```powershell
dotnet test whatsapp-app/Luma.sln
```

Status atual: 123 testes passando.

Web:

```powershell
cd web
npm run lint
npm run build
```

Docker:

```powershell
cd whatsapp-app
docker compose --env-file .env -f docker-compose.yml config --quiet
docker compose --env-file .env -f docker-compose.yml build api web
```

## WhatsApp com Twilio

Webhook:

```txt
POST /webhooks/twilio/whatsapp
```

Para testar localmente, exponha a API com ngrok ou equivalente:

```powershell
ngrok http 5050
```

Configure no Twilio Sandbox:

```txt
https://SEU-TUNEL/webhooks/twilio/whatsapp
```

Método:

```txt
POST
```

## Mercado Pago

O checkout usa Checkout Bricks.

Cartão de teste:

```txt
4242 4242 4242 4242
```

Mais detalhes:

```txt
specs/pagamentos-mercadopago.md
```

## Redis

Local:

```env
REDIS_CONNECTION_STRING=redis:6379
```

Render/API:

```env
Redis__ConnectionString=HOST:PORT,user=default,password=SENHA
```

## R2

O bucket atual é `luma`, com prefixo `baby-image-generation/`.

Use uma Lifecycle Rule no R2 para remover objetos desse prefixo depois de 1 dia. Não apague instantaneamente, porque Twilio/Meta pode buscar a mídia com atraso ou retry.

## Notificações

O worker de notificações existe, mas deve ficar desligado até os templates Twilio serem aprovados:

```env
Notifications__WorkerEnabled=false
```

Depois dos templates:

```env
Notifications__WorkerEnabled=true
```

## Deploy no Render

API:

```env
OpenAI__ApiKey=
OpenAI__Model=gpt-5.4-mini
ElevenLabs__ApiKey=
Privacy__EncryptionEnabled=true
Privacy__EncryptionKey=
Privacy__LookupPepper=
Privacy__ActiveKeyId=prod-2026-01
Redis__ConnectionString=
ConnectionStrings__DefaultConnection=
MercadoPago__AccessToken=
MercadoPago__PublicKey=
MercadoPago__SellerId=
MercadoPago__TestMode=false
MercadoPago__WebhookSecret=
Resend__ApiKey=
Email__From=Luma <noreply@ia-luma.com.br>
Email__SupportTo=lumasuporte.ia@gmail.com
Email__PasswordResetExpirationMinutes=30
Email__MaxSupportAttachments=3
Email__MaxSupportAttachmentBytes=5242880
Email__SupportDailyLimit=5
Email__WebBaseUrl=https://ia-luma.com.br
Email__Templates__Welcome=
Email__Templates__SubscriptionCreated=
Email__Templates__PasswordReset=
Email__Templates__SupportAdmin=
Email__Templates__SupportUserConfirmation=
Twilio__AccountSid=
Twilio__AuthToken=
Twilio__WhatsAppFrom=whatsapp:+16204008668
Twilio__VerifyServiceSid=
Twilio__VerifyChannel=whatsapp
```

Web:

```env
LUMA_API_BASE_URL=https://sua-api
NEXT_PUBLIC_API_BASE_URL=https://sua-api
NEXT_PUBLIC_BASE_URL=https://sua-web
MERCADOPAGO_PUBLIC_KEY=
NEXT_PUBLIC_LUMA_WHATSAPP_NUMBER=+16204008668
LUMA_COOKIE_SECURE=true
```

## Documentação

Principais documentos:

- `specs/especificacao-bot-ciclo-menstrual-whatsapp.md`
- `specs/especificacao-stacks-luma.md`
- `specs/roadmap-proximas-etapas-luma.md`
- `specs/plano-fechamento-v1-operacional.md`
- `specs/plano-final-v1-gravidez-bebe-calendario.md`
- `specs/pagamentos-mercadopago.md`
- `specs/proposta-migracao-openai-luma.md`
- `specs/plano-criptografia-dados-reais-usuarios-luma.md`

## Tool Calling e RAG

O fluxo usa function calling da OpenAI com dispatcher direto e serviços autorizados
em C#/.NET 10, além de busca híbrida em PostgreSQL com pgvector. O MCP interno foi
removido; não existe servidor MCP público. Webhooks entram em inbox persistente,
registros e respostas usam transações curtas/outbox, e imagens têm trabalhos duráveis.
Consulte [a arquitetura atual](specs/tool-calling-e-mensageria-duravel.md) para
continuidade entre mensagens, idempotência, retentativas, privacidade e operação.
Os detalhes do acervo permanecem na [documentação do RAG](specs/arquitetura-mcp-rag.md).

O [inventário do acervo e a importação de PDFs](specs/acervo-rag.md) detalham as
fontes aprovadas, licenças, conteúdo dos planos, classificações de acesso e
avaliações de recuperação. Não há leitura de PDFs durante cada conversa.
