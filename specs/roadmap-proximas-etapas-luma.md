# Roadmap da Luma

Última atualização: 10/11/2026.

## Estado Atual

A Luma está na reta final da V1 operacional. O MVP de WhatsApp, cadastro, ciclo menstrual, gravidez, web, Mercado Pago, Redis, notificações estruturais, áudio, imagem educativa, calendário e criptografia de dados reais foi implementado.

Status resumido:

- Etapa 1: concluída.
- Etapa 1.1: concluída.
- Etapa 2: concluída.
- Etapa 3: concluída.
- Etapa 4: function calling direto e RAG híbrido com pgvector; o MCP interno foi substituído. Veja [arquitetura atual](tool-calling-e-mensageria-duravel.md).
- Etapa 5: implementada como primeira versão SaaS.
- Etapa 5.1: concluída.
- Etapa 6: parcialmente concluída.
- Etapa 7: concluída como primeira camada de privacidade em repouso.

## Etapa 1 - App Inicial e Cadastro

Status: concluída.

Inclui:

- API C#.
- Docker.
- PostgreSQL.
- Twilio WhatsApp webhook.
- Cadastro inicial.
- Consentimento.
- Nome.
- Maioridade.
- Dados básicos de ciclo.
- Persistência no banco.

## Etapa 1.1 - Método Contraceptivo

Status: concluída.

Inclui:

- Pergunta sobre método contraceptivo no fim do cadastro.
- Normalização de respostas como pílula, injeção, DIU, implante, camisinha, nenhum, outro e prefiro não informar.
- Persistência no banco.

## Etapa 2 - Ciclo Menstrual Completo

Status: concluída.

Inclui:

- Início e término da menstruação.
- Fluxo.
- Sintomas.
- Humor.
- Duração média.
- Estimativa de próxima menstruação.
- Estimativa de atraso.
- Intenções fora de ordem.
- Consulta de dados históricos.

## Etapa 3 - Gravidez

Status: concluída.

Inclui:

- Modo gravidez.
- Data da última menstruação.
- Semanas de gestação.
- Data provável do parto.
- Sangramento na gravidez.
- Sintomas.
- Consulta pré-natal.
- Ultrassom.
- Guardrails médicos.

## Etapa 4 - Luma Inteligente com IA, RAG e Tools

Status: RAG vetorial integrado; transporte MCP interno substituído por dispatcher direto e mensageria durável em 28/11/2026.

Inclui:

- OpenAI como motor de IA.
- Ollama removido.
- Dispatcher direto com schemas, ferramentas autorizadas, inbox/outbox e trabalhos persistentes.
- Backend autoritativo.
- Resposta final humanizada pela IA.
- RAG com embeddings, pgvector, full-text português, fontes e publicação transacional versionada.
- Acervo de 47 trechos, cinco PDFs e fichas do produto, aprovado pelo responsável; manifesto com ressalvas e referências por uso efetivo. Detalhes em [acervo-rag.md](acervo-rag.md).
- Filtros de visibilidade, revisão vencida e abstenção sem evidência, sem devolver documentos brutos em falhas.
- Memória curta criptografada e confirmação de intenções fora da ordem do cadastro.
- Recibos idempotentes e serialização por usuária em PostgreSQL.
- Testes de protocolo, fluxos, recuperação e concorrência com PostgreSQL real.
- Guardrails fixos.

Próxima evolução:

- Ampliar o acervo editorial inicial com revisão clínica e fontes versionadas.
- Expandir avaliações de interpretação com cenários reais anonimizados.
- Painel de observabilidade de custo e latência, sem conteúdo sensível nos logs.

## Etapa 5 - SaaS Web e Assinaturas

Status: implementada.

Inclui:

- Landing page.
- Login.
- Cadastro web.
- Perfil.
- Planos.
- Checkout Bricks.
- Assinaturas.
- Cancelamento.
- Retomada.
- Troca de plano.
- Troca de cartão.
- Webhooks Mercado Pago.

## Etapa 5.1 - WhatsApp Responde Apenas Assinantes

Status: concluída.

Inclui:

- Validação de plano ativo pelo número de telefone.
- Normalização de celular brasileiro.
- Bloqueio de conversa quando não há plano válido.

## Etapa 6 - Operação e Proteções

Status: parcialmente concluída.

Implementado:

- Rate limit com Redis.
- Deduplicação de webhook.
- Lock por telefone.
- Bloqueio defensivo de grupo.
- Worker de notificações estruturado.
- Preferências de notificação.
- Transcrição de áudio via ElevenLabs para plano Essencial.
- Bloqueio de áudio, imagens e notificações para plano Básico.

Pendente:

- Criar/aprovar templates Twilio/Meta.
- Ativar worker de notificações em produção.
- Testar mensagens proativas reais fora da janela de 24h.
- Melhorar painel administrativo.
- Adicionar monitoramento de erros/custos.

## Etapa 7 - Privacidade e Criptografia de Dados Reais

Status: concluída como primeira camada operacional.

Implementado:

- Criptografia de campos sensíveis com AES-GCM.
- Hashes HMAC para busca por e-mail, CPF e telefone.
- Backfill automático no startup da API para dados já existentes.
- Busca por `EmailHash`, `CpfHash` e `PhoneHash` nos fluxos principais.
- Criptografia de e-mail, CPF, nome, telefone, nome de exibição, telefone de assinatura, metadados de eventos, payloads pendentes, corpo de mensagens quando salvo, método contraceptivo e conversas bloqueadas.
- Variáveis `Privacy__EncryptionEnabled`, `Privacy__EncryptionKey`, `Privacy__LookupPepper` e `Privacy__ActiveKeyId`.

Observação:

- Datas operacionais continuam em colunas próprias para manter calendário, notificações e cálculos funcionando.
- Uma próxima evolução pode criptografar datas exatas usando índices cegos por mês/dia.

## Meta para V1.0.0

Para considerar a V1.0.0 pronta para piloto:

1. API e Web deployadas no Render ou ambiente equivalente.
2. Postgres gerenciado configurado.
3. Redis Cloud configurado.
4. Mercado Pago em modo produção com produtos e preços reais.
5. Twilio WhatsApp Business fora do Sandbox.
6. Templates de notificação aprovados.
7. Worker de notificações habilitado.
8. Logs e alertas mínimos configurados.
9. Política de privacidade e termos publicados.
10. Testes principais passando no CI.
11. Chaves de privacidade configuradas e guardadas com segurança no ambiente de produção.

## Pós-V1

Possíveis etapas para V2:

- Painel administrativo.
- Métricas de retenção e uso.
- RAG com base médica revisada.
- Histórico visual do ciclo.
- Exportação de dados da usuária.
- Lembretes avançados por tipo de contraceptivo.
- Suporte a reembolso/gestão financeira mais completa.
- Melhorias de LGPD, auditoria e exclusão de conta.
- Criptografia de datas exatas com índices cegos.
