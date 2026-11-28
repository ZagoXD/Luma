# Tool calling, continuidade e mensageria durável

## Objetivo e escopo

Implementação de 28/11/2026 em C#/.NET 10. Substitui o MCP interno por despacho
direto de ferramentas, sem mudar provedor, preços, franquias ou corpus do RAG.
Não cria servidor MCP remoto. A exposição futura deve ser outro adaptador para
os mesmos serviços autorizados, não uma duplicação de regras de negócio.

## Fluxo

```text
Twilio → valida assinatura/conta/destinatário e tipo → inbox PostgreSQL → ACK
  → worker por conversa → comandos determinísticos ou contexto/LLM
  → function_call → valida schema/escopo → dispatcher → serviço autorizado
  → transação curta: registros + recibos + outbox → commit
  → worker de saída → Twilio → WhatsApp
```

Grupos e conteúdos não suportados continuam recebendo respostas determinísticas.
Mensagens aceitas recebem TwiML vazio após persistência; a resposta conversacional
é enviada pela API da Twilio, não fica presa ao timeout do webhook. Áudio passa
pelas verificações de plano/cota antes de transcrição. O texto transcrito é
persistido no trabalho antes de prosseguir. Uma transcrição iniciada cujo resultado
se perdeu não é repetida automaticamente: orienta-se enviar texto.
Uma reserva de cota pode ser retomada pelo mesmo trabalho antes de iniciar a
chamada ao modelo. Se já existe recibo de início dessa chamada, não se repete a
interpretação paga automaticamente. O custo e a cota não são duplicados na retomada.

## Contratos e autorização

`AssistantTool` descreve nome, finalidade e schema. `AssistantToolDispatcher`
recusa ferramentas desconhecidas e argumentos inválidos antes do callback.
O modelo não fornece identidade, telefone ou credenciais. O callback continua
vinculado à usuária identificada no backend, verificando consentimento, cadastro,
benefícios e regras de datas. O acesso é verificado novamente antes de mutações.
Limites de chamadas, operações em lote, fontes e tempo continuam no orquestrador.

Não há cliente, servidor, pipes nem dependência ModelContextProtocol na aplicação.
Responses API, schemas e serviços de negócio permanecem separados. Consultas ao
RAG continuam usando a busca híbrida existente, não um reranker novo.

## Idempotência, ordem e transações

- `durable_work`: inbox, outbox e imagens; unicidade por tipo e recibo do provedor.
- A mesma mensagem não pode ser reaproveitada com outra identidade no store.
- Uma posição sequencial no PostgreSQL determina ordem, inclusive timestamps iguais.
- Claim usa advisory lock apenas durante a seleção, com lease/token e cinco minutos
  de validade; chamadas externas não seguram essa transação.
- Por tipo de trabalho, só o primeiro trabalho disponível da conversa pode avançar.
  A espera de uma conversa não impede outra. Retentativas respeitam essa ordem.
- `assistant_turns` permite recuperar a resposta de uma mensagem já concluída.
- `assistant_tool_executions` registra nome e resultado protegido da ferramenta.
- `conversation_checkpoints` guarda versão e esclarecimento pendente protegido.
- A criação inicial da usuária/checkpoint usa uma transação curta. Ela termina antes
  da LLM. A primeira mutação abre outra transação, adquire o lock e verifica a versão.
- Os registros compatíveis em lote, seus recibos e a resposta pendente são atômicos.
  Falha em um registro desfaz o lote. Custos já incorridos não são desfeitos.
- Uma versão de conversa alterada durante a interpretação impede gravar o plano
  obsoleto. Esse versionamento é do fluxo conversacional, não de toda tabela do produto.

## Entrega e trabalhos demorados

O worker tem concorrência limitada e deadline por tentativa inferior ao lease.
Falhas de processamento têm até cinco tentativas, com espera progressiva.
Ao reiniciar, mensagens em processamento com lease vencido podem ser retomadas.

**Não há promessa de exactly-once na Twilio.** Falha de rede, timeout ou lease
vencido durante envio deixam a entrega `unknown`, sem reenvio automático. Apenas
rejeições explicitamente classificadas como retryable admitem nova tentativa.
O SID retornado é persistido quando disponível. `completed` significa aceitação
do envio, não confirmação de leitura ou entrega no aparelho.

A fila de imagens deixa de usar Channel em memória: o pedido é salvo pela transação
da conversa. O worker verifica conta, telefone e benefício antes e depois da geração,
e grava a mídia na outbox antes de encerrar o trabalho. Geração com resultado incerto
fica `unknown`; não se paga outra geração automaticamente. A expiração no R2 permanece.
Respostas de texto/mídia com mais de 23 horas não tentam ultrapassar a janela de
atendimento do WhatsApp. Lembretes proativos continuam no worker próprio com templates.

## Continuidade conversacional

Até quatro interações dos últimos sete dias são enviadas como mensagens `user` e
`assistant`, limitadas a 600 caracteres por lado; não são concatenadas à instrução
de sistema. O histórico não prova que uma operação foi executada.

`ask_clarification` encerra a resposta com pergunta fixa e, após consentimento,
salva pedido original, pergunta, recibo e data de referência por até 24 horas.
Correções curtas como `menstruei**`, `quis dizer...` e respostas curtas compatíveis
podem continuar o pedido. Datas relativas do pedido original preservam sua referência,
inclusive após meia-noite. O modelo ainda interpreta a semântica; o backend não
transforma qualquer texto curto em uma gravação automaticamente.

Mutações bem-sucedidas limpam a pendência. Expiração impede reutilizá-la como estado
autoritativo; nova ambiguidade exige esclarecimento. Registros já efetuados não são
reexecutados pelo mesmo recibo. Correções de fatos já gravados devem seguir o fluxo
de alteração, não ser tratadas como novo início menstrual.

## Privacidade e observabilidade

Payloads de trabalho, esclarecimentos e resultados de ferramentas usam os mesmos
conversores AES-GCM e chaves existentes. Uma inbox precisa guardar transitoriamente
o conteúdo para processamento; isso não é inclusão no histórico clínico.
Payloads concluídos são esvaziados; metadados/pendências de trabalhos são removidos
após sete dias. Turnos e execuções de ferramentas têm expurgo global após 30 dias.
Esclarecimentos expirados são limpos em manutenção periódica de 15 minutos.
Exclusão de conta remove também essas filas, checkpoints e execuções. Saídas vinculadas
à conta verificam se o telefone ainda pertence a ela antes de enviar.

Logs de worker usam WorkId e tipo, sem texto, áudio, argumentos ou erros brutos
de provedores. `UsageCall.OperationId` associa consumo à operação. ActivitySource
e Meter `Luma.Messaging` expõem contagem por estado, duração e idade na fila.
Isso é instrumentação, não um dashboard/exportador OpenTelemetry já contratado.

## Configuração e operação

Não são necessárias novas credenciais ou serviços externos. Defaults:

```text
Messaging__WorkerEnabled=true
Messaging__Concurrency=2
Messaging__MaxPendingPerConversation=20
```

São configurações .NET; os defaults funcionam sem adicionar variáveis ao Compose.
Com worker desligado, o webhook ainda persiste mensagens, mas elas não recebem
resposta até reativação. Não desligar esse worker em um canal que deve atender.
As migrações são aditivas e executadas no startup sob o lock já existente. Fazer
backup antes do deploy. Não executar versões antigas e novas simultaneamente
sobre o mesmo canal durante a troca do modo síncrono para assíncrono.

Operação administrativa: consultar apenas Id, Kind, State, Attempts, CreatedAt,
AvailableAt, LeaseUntil, ProviderSid e ErrorCode. Nunca imprimir Payload ou dados
pessoais nos logs. Agrupar por estado para identificar `failed` e `unknown`.
Investigar `unknown` no provedor antes de qualquer reenvio manual; não basta mudar
o estado para pending. Gerar outra imagem também pode gerar uma nova cobrança.

## Validação e limitações

Testes usam modelos, transcrição e emissores simulados. Integração usa PostgreSQL
isolado para disputa de claims, deduplicação, replay, transações e recuperação.
Cobrem continuidade, versionamento obsoleto, saída após troca de telefone, entrega
incerta e preservação de comandos determinísticos, autorização, RAG e lotes.
Não se confundem esses testes com medição da compreensão de um modelo real:
avaliação linguística paga e confirmação real da entrega ficam para uma validação
controlada após revisão. Não houve deploy nem ativação da AWS nesta entrega.

## Ampliação dos testes de jornada e falhas

O PR inclui cenários executáveis adicionais, sem chamadas pagas. Os scripts do
modelo são oráculos de execução, não simulações de precisão linguística:

| Arquivo de testes | Cobertura principal |
| --- | --- |
| ConversationJourneyTests | Cadastro completo, respostas numéricas, correções, meia-noite, expiração, memória limitada e isolada, cotas e autorização revogada |
| DurableFailureScenarios | Falha durante transcrição, retentativas, leases, prazo de atendimento, consentimento no envio e resultados incertos |
| PostgresMessagingResilienceTests | Claims concorrentes, fencing do lease, lotes atômicos, replay, ordem e transições de cadastro persistidas |
| UsageBoundaryScenarios | Últimos segundos de áudio, limites concorrentes reais, virada mensal no fuso e mudança de plano sem zerar consumo |
| AssistantFaultMatrixTests | Chamadas malformadas, argumentos de outra identidade, loops, orçamento de ferramentas, referências inválidas e instruções em conteúdo recuperado |
| ProviderResponseMatrixTests | Respostas HTTP de erro, envelopes incompletos, contagens inválidas e mensagens malformadas do provedor |
| ImageLifecycleScenarios | Perda de consentimento, idade, plano, telefone ou conta antes e durante a geração |
| MessagingPrivacyScenarios | AES-GCM verificado diretamente no PostgreSQL, roundtrip e expurgo sem apagar registros clínicos |
| NotificationProcessorTests | Datas locais em São Paulo, Manaus, Rio Branco e Noronha, fuso UTC+14 e hora repetida por horário de verão sem duplicar lembrete |

Falhas encontradas e corrigidas com esses testes:

- O início da transcrição agora fica no payload protegido do trabalho, separado de
  ErrorCode. Retry e recuperação de lease não podem apagar essa evidência e cobrar
  outra transcrição automaticamente.
- Ferramentas pessoais e a conclusão da resposta revalidam o estado atual; não
  dependem apenas do snapshot anterior à chamada da LLM. Escritas bloqueiam a linha
  da usuária durante a transação curta. Comparações de consentimento respeitam a
  precisão de microssegundos do PostgreSQL.
- A transição legítima para bloqueio de menor de idade é confirmada no banco, não
  confundida com uma revogação concorrente. Mensagens posteriores não alimentam o
  histórico de saúde dessa conta bloqueada.
- Imagens revalidam também consentimento, cadastro e idade antes/depois da geração;
  respostas pessoais na outbox revalidam consentimento antes do envio.
- Envelopes e chamadas incompletos retornam falha controlada. Referências exibidas
  precisam de URL HTTPS absoluta, sem credenciais embutidas.
- Perguntas reconhecidas como estritamente informativas recebem catálogo sem
  ferramentas de escrita clínica. Pedidos mistos com ações explícitas continuam
  suportados. Essa restrição conservadora não constitui prova geral contra prompt
  injection nem substitui autorização e revisão das fontes.

Cada fixture PostgreSQL nova usa schema próprio e libera o pool correspondente,
evitando dependência da ordem dos testes e acumulação de conexões no CI.
