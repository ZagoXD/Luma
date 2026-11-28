# Luma: ferramentas e RAG

## Estado da implementação

A arquitetura atual usa C#/.NET 10, function calling e dispatcher direto.
O transporte MCP interno foi removido em 28/11/2026. Este arquivo conserva os
procedimentos do RAG; consulte [tool calling e mensageria durável](tool-calling-e-mensageria-duravel.md)
para inbox/outbox, autorização, transações, continuidade e recuperação.

## Caminho de uma mensagem

1. O webhook valida origem, conta e destinatário e persiste uma inbox antes do ACK.
2. O worker processa cada conversa em ordem, sem bloquear outras conversas.
3. Contexto autorizado e histórico limitado são enviados ao modelo.
4. Function calls passam por schemas, limites e dispatcher C# vinculado à usuária.
5. Os serviços autorizam a operação. Escritas, recibos e resposta pendente usam
   uma transação curta; não há transação aberta durante chamadas à LLM.
6. O resultado real volta como function_call_output quando precisa de elaboração.
   Registros e outras respostas fixas não exigem outra chamada ao modelo.
7. A outbox envia a resposta pelo WhatsApp. Falhas de entrega incertas não são
   repetidas automaticamente.

As ferramentas continuam cobrindo cadastro, preferências, ciclo, sintomas,
calendário, gravidez, desenvolvimento, imagens, notificações e conhecimento.
O padrão permite cinco chamadas de ferramenta, três turnos do modelo e até
três registros compatíveis por mensagem, com validação e rollback do lote.
Não existe endpoint MCP público nem dependência do SDK MCP em runtime.

## Conhecimento e publicação

`src/Luma.Api/Knowledge/corpus.json` contém 47 trechos gerados a partir de cinco
PDFs e 17 fichas editoriais/produto. O manifesto, páginas, hashes e licenças estão
documentados em [acervo-rag.md](acervo-rag.md). Aprovação editorial não equivale
a revisão clínica. As duas fontes rejeitadas foram removidas. O responsável
aprovou o acervo e o uso da cartilha Dignidade Menstrual, com as ressalvas de
licença externa e revisão independente registradas no manifesto.

Só documentos com status `approved` entram no índice. Conteúdo clínico mais amplo,
tratamentos ou novas orientações individuais exigem revisão profissional antes
de ampliar esse acervo. A assistente não diagnostica nem prescreve.

`KnowledgeStore.PublishAsync` calcula o hash da versão e gera embeddings somente
para uma publicação nova. O padrão usa `text-embedding-3-small` com 512 dimensões.
As instâncias compartilham um lock de publicação e não indexam o mesmo acervo duas vezes.

`luma_knowledge` guarda trechos e vetores por versão; `luma_knowledge_active`
seleciona a versão publicada. A troca é transacional. Falha durante nova publicação
preserva o índice anterior. Reativar um acervo já indexado não chama embeddings.
Uma falha de publicação interrompe o startup dessa instância, sem apagar o índice
anterior. Corrija a configuração ou restaure o acervo anterior para reiniciar;
não existe publicação parcial nem uso silencioso de conhecimento não indexado.
No acervo inicial pequeno, a busca vetorial é exata, sem índice ANN.

A busca combina similaridade de cosseno, full-text português e fusão de rankings.
Aplica visibilidade e validade de revisão antes de retornar resultados. Informações
do produto não expõem URLs internas; somente referências educativas públicas são exibidas.
Uma correspondência lexical não contorna o limiar semântico. Sem evidência,
o backend retorna o limite sem permitir uma resposta especulativa do modelo.
Quando a API de embeddings falha na consulta, há fallback full-text. Sem evidência,
a assistente informa o limite. Só fontes públicas explicitamente citadas pelo modelo,
entre as retornadas pela ferramenta, acompanham a resposta. O escopo de busca separa
produto e saúde para evitar referências tematicamente indevidas,
com URLs preservadas pelo formatador.

Para reverter uma publicação, restaure a versão anterior do arquivo e reinicie a API.
Também é possível ajustar o ponteiro `luma_knowledge_active.release` por operação
administrativa para uma versão já existente. Uma próxima publicação no startup
volta a selecionar a versão do arquivo instalado.

## Estado e privacidade

Datas e cálculos pessoais continuam em tabelas do produto. O RAG contém somente
conhecimento geral. A IA consulta dados pessoais por ferramentas vinculadas à identidade autorizada.
Não há treinamento com dados de usuárias.

`assistant_turns` guarda os recibos e a memória curta. Request e Reply usam
AES-GCM com as chaves já existentes de privacidade. Antes do consentimento,
o texto de entrada não é persistido nessa memória. Dados fora da etapa só são
guardados como intenção após consentimento e exigem confirmação ao concluir
o cadastro. A data original fica explícita, mesmo se a confirmação ocorrer depois.

A memória contextual usa sete dias e quatro turnos. Registros de turnos e execuções
de ferramentas com mais de 30 dias são removidos pela manutenção periódica global.
Os registros clínicos estruturados não são apagados por essa rotina.

Logs registram ferramentas, sucesso, versão do índice e tokens, sem conteúdo da conversa.
As chamadas novas à OpenAI usam `store=false`.

## Operação

Novas variáveis do Compose:

```env
LUMA_ASSISTANT_ENABLED=true
LUMA_ASSISTANT_MAX_MODEL_TURNS=3
LUMA_ASSISTANT_MAX_TOOL_CALLS=5
LUMA_ASSISTANT_TIMEOUT_SECONDS=10
LUMA_RAG_ENABLED=true
LUMA_RAG_EMBEDDING_MODEL=text-embedding-3-small
LUMA_RAG_DIMENSIONS=512
```

Fora do Compose, os equivalentes são `Assistant__Enabled`,
`Assistant__MaxModelTurns`, `Assistant__MaxToolCalls`,
`Assistant__TimeoutSeconds`, `Rag__Enabled`, `Rag__EmbeddingModel`
e `Rag__Dimensions`. A chave da OpenAI continua em `OpenAI__ApiKey`.

`docker compose up -d --build` aplica schema, publica o acervo e inicia as APIs.
O banco usa a imagem `pgvector/pgvector:pg16` e preserva o volume PostgreSQL 16.
Faça backup antes de atualizar uma instalação existente.

Desligar `LUMA_ASSISTANT_ENABLED` retoma o caminho legado para rollback operacional.
Os serviços novos não chamam o seletor legado de intenções.

Dev e produção possuem bancos, Redis, índices e configurações separados, conforme
o deploy atual. Use contas de teste em dev para alterações de registros. O worker
de lembretes permanece habilitado somente em produção, conforme sua configuração.

O limite de dez segundos da orquestração contém o processamento pelo worker;
o webhook confirma a inbox antes disso. O texto final pode voltar ao resultado
autoritativo em timeout; geração de imagem usa trabalho persistente separado.

## Validação e revisão

Testes unitários simulam respostas da OpenAI sem consumir crédito.
Testes de integração exercitam publicação, recuperação, fallback e concorrência
em PostgreSQL real. Configure `LUMA_INTEGRATION_DATABASE` com um banco isolado
para executá-los; o CI já fornece um PostgreSQL com pgvector.

Na revisão manual pelo sandbox, exercite:

- Pergunta pessoal sobre duração da menstruação e última menstruação.
- `menstruei ontem` e correção da duração habitual sem encerrar o ciclo.
- `menstruei hoje` durante a pergunta do nome, conclusão e confirmação posterior.
- Cadastro com `não lembro` para a data, alternativas numéricas e linguagem informal.
- Pergunta geral sobre previsão usando fontes.
- Ausência de evidência e tentativa de sair do escopo.
- Gravidez relatada, semanas, DPP, tamanho educativo e sangramento.
- Horários distintos de notificação, Essencial e bloqueio no Básico.
- Reentrega do mesmo MessageSid sem duplicação.

Chamadas reais usadas na validação são poucas e registradas no PR. O teste HTTP
assinado percorre a URL pública do sandbox e o protocolo MCP; ele não substitui
a verificação visual de entrega no aplicativo WhatsApp do celular.
