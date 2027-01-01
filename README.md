# fiapx-identity-service

Serviço de identidade da plataforma **FIAP X**: cadastro e login por usuário e senha, emissão de JWT RS256 e
publicação do JWKS ([ADR-0011](https://github.com/FiapXHacka/fiapx/blob/main/docs/adr/0011-autenticacao-jwt-rs256.md)).
Publica `user.registered` via outbox transacional.

> Parte da plataforma FIAP X: arquitetura, ADRs e contratos ficam em [`FiapXHacka/fiapx`](https://github.com/FiapXHacka/fiapx).

[![Quality Gate](https://sonarcloud.io/api/project_badges/measure?project=FiapXHacka_fiapx-identity-service&metric=alert_status)](https://sonarcloud.io/summary/new_code?id=FiapXHacka_fiapx-identity-service)

## Platform overview

```
Cliente ── API Gateway ── /auth/*, /.well-known/* ──▶ identity-service (este repo)
                                                                   │ identity_db (users, outbox_messages)
                                                                   └─ outbox relay ── user.registered ──▶ RabbitMQ (fiapx.events)
                                                                                                          └─▶ notification-service
```

## Status

| Issue | Escopo | Situação |
|---|---|---|
| #1 | Scaffold: Clean Architecture, EF Core, outbox + relay, health, OpenTelemetry, CI + Sonar | feito |
| #2 | `POST /auth/register` | feito |
| #3 | `POST /auth/login`, JWKS e OIDC discovery | feito |
| #4 | Relay publicando `user.registered`: teste de contrato, broker fora do ar, trace do publish | feito |
| #5 | Rate limit do login (5/min por IP + e-mail, Redis) | feito |

## Estrutura

```
src/
  FiapX.Identity.Domain/          entidade User e invariantes (sem dependências)
  FiapX.Identity.Application/     casos de uso (cadastro, login), portas e eventos de integração
  FiapX.Identity.Infrastructure/  EF Core (Npgsql, snake_case), migrations, mensageria (CloudEvents, outbox, RabbitMQ), hash, JWT e rate limit (Redis)
  FiapX.Identity.Api/             Minimal API, health checks, OpenTelemetry
tests/
  FiapX.Identity.UnitTests/         domínio, casos de uso, envelope CloudEvents, contrato contra o asyncapi.yaml, opções
  FiapX.Identity.IntegrationTests/  API real + Postgres, RabbitMQ e Redis via Testcontainers
db/schema.sql                     script idempotente gerado das migrations (verificado no CI)
```

### Mensageria (ADR-0006, ADR-0007)

- O evento é gravado em `outbox_messages` **na mesma transação** da mudança de negócio (`IEventOutbox.Enqueue` + `SaveChanges`).
- O `OutboxRelay` publica em ordem, com *publisher confirms*, na exchange topic `fiapx.events` (routing key = tipo do evento).
  As linhas são travadas com `FOR UPDATE SKIP LOCKED`, então várias réplicas podem rodar o relay sem publicar duas vezes.
  Falha no broker: a mensagem continua pendente, `attempts` é incrementado e o relay faz backoff exponencial.
- Publicação com `mandatory`: sem fila vinculada, o evento continua na outbox em vez de ser descartado.
- As exchanges (`fiapx.events`, `fiapx.dlx`) são declaradas de forma idempotente ao abrir o canal.
- Broker fora do ar: o cadastro continua respondendo `201` (o evento fica na outbox), o `/health/ready` responde `200 Degraded`
  e, quando o broker volta, o relay reconecta e publica sozinho (`BrokerOutageTests`, com RabbitMQ real derrubado e religado).
- O span `user.registered publish` é filho do `traceparent` gravado no envelope: cadastro → publish → consumo ficam no mesmo trace.

#### Teste de contrato (ADR-0006, ADR-0016)

`tests/FiapX.Identity.UnitTests/Contracts/asyncapi.yaml` é uma **cópia idêntica** de
[`fiapx/docs/contracts/asyncapi.yaml`](https://github.com/FiapXHacka/fiapx/blob/main/docs/contracts/asyncapi.yaml).
Os testes carregam o payload da mensagem `UserRegistered` (com os `$ref` resolvidos) e validam com JSON Schema o evento
gerado pelo serviço, o exemplo do contrato e o evento que chega na fila; eventos inválidos precisam ser recusados.
Quando o contrato mudar no `fiapx`, copie o arquivo de novo (o `scripts/verify.sh` do workspace avisa com ⚠ se divergir).

## Configuração

Chaves canônicas da plataforma (as mesmas nos três serviços .NET). Credenciais só por variável de ambiente, nunca no `appsettings.json`.

| Chave (env) | Padrão | Descrição |
|---|---|---|
| `ConnectionStrings__Postgres` | — | Obrigatória (`Host=…;Database=identity_db;Username=identity_svc;Password=…`) |
| `RabbitMq__Uri` | — | Obrigatória (`amqp://user:pass@rabbitmq:5672/`) |
| `ConnectionStrings__Redis` | — | Redis do rate limit (`redis:6379`; na AWS, `fiapx/redis` do `fiapx-infra-k8s`). Vazia: o limite falha aberto |
| `RateLimiting__Login__PermitLimit` / `RateLimiting__Login__Window` | `5` / `00:01:00` | Tentativas de login por IP + e-mail por janela |
| `ASPNETCORE_FORWARDEDHEADERS_ENABLED` | `false` | `true` atrás do gateway (Compose e AWS): o IP do cliente é a última entrada do `X-Forwarded-For` |
| `RabbitMq__ClientName` | `identity-service` | Nome da conexão no RabbitMQ |
| `RabbitMq__Exchange` | `fiapx.events` | Exchange topic dos eventos |
| `RabbitMq__DeadLetterExchange` | `fiapx.dlx` | Exchange de dead-letter |
| `Outbox__Enabled` / `Outbox__PollInterval` / `Outbox__BatchSize` / `Outbox__MaxBackoff` | `true` / `00:00:01` / `50` / `00:00:30` | Relay da outbox |
| `Auth__Issuer` | — | Obrigatória. URL pública do emissor (o gateway; `http://localhost:8080` localmente), gravada no `iss` exatamente como configurada |
| `Auth__Audience` | `fiapx-api` | Audiência dos tokens |
| `Auth__SigningKeyPath` | — | Arquivo PEM com a chave privada RSA (PKCS#8 ou PKCS#1, ≥ 2048 bits). Na AWS, o segredo do Secrets Manager montado pelo CSI driver |
| `Auth__GenerateSigningKey` | `false` | `true` gera uma chave em memória ao subir (docker-compose e testes; **só com uma réplica**, os tokens morrem no restart) |
| `Auth__AccessTokenLifetime` | `01:00:00` | Validade do access token |
| `Database__MigrateOnStartup` | `false` | `true` no docker-compose: aplica as migrations ao subir |
| `OTEL_EXPORTER_OTLP_ENDPOINT` | — | Liga a exportação OTLP (ex.: `http://otel-lgtm:4317`) |
| `OTEL_SERVICE_NAME` | `identity-service` | Nome do serviço nos traces |

Endpoints: `GET /health/live` (sem dependências) e `GET /health/ready` (exige o Postgres; RabbitMQ fora responde `200` com status `Degraded`, porque a outbox continua aceitando).

### `POST /auth/register` (ADR-0011)

Corpo `{ "name", "email", "password" }`. Senha de 8 a 128 caracteres, guardada só como hash PBKDF2 do `PasswordHasher<T>`.
O e-mail é gravado como digitado (só com trim) e conferido sem diferenciar maiúsculas pelo índice único `ux_users_email_lower`.

| Resposta | Quando |
|---|---|
| `201` `{ "id", "name", "email" }` | cadastro feito; usuário e `user.registered` gravados na mesma transação |
| `400` ProblemDetails | e-mail, nome ou senha inválidos, campo ausente ou JSON malformado |
| `409` ProblemDetails | e-mail já cadastrado, com qualquer combinação de maiúsculas |

### `POST /auth/login` (ADR-0011)

Corpo `{ "email", "password" }`. O e-mail é conferido sem diferenciar maiúsculas (`lower(email)`, pelo índice único).

| Resposta | Quando |
|---|---|
| `200` `{ "accessToken", "expiresIn" }` | JWT RS256 com `sub` (id), `email`, `name`, `iss`, `aud=fiapx-api`, `iat`/`nbf`/`exp`; `expiresIn` em segundos (3600) |
| `400` ProblemDetails | e-mail ou senha ausentes/vazios, ou JSON malformado |
| `401` ProblemDetails | credenciais inválidas: a mesma resposta para e-mail inexistente e senha errada (o hash é calculado nos dois casos) |
| `429` ProblemDetails + `Retry-After` | mais de 5 tentativas no minuto para o mesmo IP + e-mail, mesmo com a senha certa |

#### Rate limit (ADR-0010)

- **Janela fixa no Redis, compartilhada pelas réplicas:** uma chave por IP + e-mail e minuto, com `INCR` e expiração
  no mesmo script Lua. Toda tentativa conta, certa ou errada, antes de a senha ser conferida.
- **Chave:** SHA-256 do IP e do e-mail como o login compara (trim, sem diferenciar maiúsculas). O Redis não guarda e-mails.
- **IP do cliente:** com `ASPNETCORE_FORWARDEDHEADERS_ENABLED=true`, é a última entrada do `X-Forwarded-For`, a que o
  gateway (API Gateway na AWS, Traefik no Compose) acrescenta. As entradas anteriores vêm do cliente e são ignoradas:
  trocá-las não zera o limite (testado).
- **Redis fora do ar ou lento (500 ms):** o login segue (falha aberta), com log `Warning` e a métrica
  `fiapx.rate_limit.fail_open{policy=login}`. Recusas contam em `fiapx.rate_limit.rejected{policy=login}`. O Redis não
  entra no `/health/ready`, porque é descartável.

### Chave de assinatura, JWKS e discovery

- `GET /.well-known/openid-configuration`: `issuer`, `jwks_uri` (montado a partir do host da requisição) e
  `id_token_signing_alg_values_supported: ["RS256"]`. É o `MetadataAddress` que o video-api e o notification usam.
- `GET /.well-known/jwks.json`: `{ "keys": [ { "kty", "use": "sig", "alg": "RS256", "kid", "n", "e" } ] }`, só a parte pública.
- O `kid` é o thumbprint RFC 7638 (base64url) da chave pública: a mesma chave dá sempre o mesmo `kid` em qualquer réplica.
- Uma chave por vez: o JWKS publica só a chave atual. Rotação = trocar o segredo e reiniciar; tokens antigos ficam
  inválidos (vivem no máximo 60 min).
- Sem `Auth__SigningKeyPath` e sem `Auth__GenerateSigningKey=true` o serviço não sobe.
- Gerar a chave para o Secrets Manager: `openssl genpkey -algorithm RSA -pkeyopt rsa_keygen_bits:2048 -out jwt-signing-key.pem`.

### Schema do banco (ADR-0009)

- As **migrations do EF Core são a fonte da verdade**. O `db/schema.sql` é a saída de
  `dotnet ef migrations script --idempotent` e serve para revisão e para aplicar o schema fora da aplicação.
- O CI falha se o modelo tiver mudanças sem migration (`dotnet ef migrations has-pending-model-changes`) ou se o
  `db/schema.sql` não tiver sido regenerado depois da última migration.
- `Database__MigrateOnStartup=true` é seguro com várias réplicas subindo juntas porque `MigrationLock` envolve a
  migração inteira num `pg_advisory_lock` de sessão. O lock nativo **não basta**: o Npgsql trava a
  `__EFMigrationsHistory` dentro da transação, e o EF Core 10 faz commit a cada migration. O lock é solto entre uma
  migration e outra, enquanto a lista de pendentes foi lida uma vez só. Com duas migrations pendentes, outra réplica
  aplica a segunda nesse intervalo, e esta falha ao aplicá-la de novo ("column already exists"). Um teste de integração
  roda 4 migrações simultâneas num banco vazio.

## Desenvolvimento

Requisitos: .NET SDK 10 (`global.json`) e Docker (Testcontainers).

```bash
dotnet tool restore                 # dotnet-ef
dotnet build
dotnet test                         # unit + integração (sobe Postgres e RabbitMQ em containers)
dotnet ef migrations add <Nome> -p src/FiapX.Identity.Infrastructure -s src/FiapX.Identity.Infrastructure \
  -o Persistence/Migrations
dotnet ef migrations script --idempotent -p src/FiapX.Identity.Infrastructure -s src/FiapX.Identity.Infrastructure \
  -o db/schema.sql                  # sempre depois de uma migration nova
docker build -t fiapx-identity-service .
```

Para subir a plataforma inteira localmente, use o `docker-compose.yml` do repositório [`fiapx`](https://github.com/FiapXHacka/fiapx).

## CI

`.github/workflows/ci.yml`: build → verificação do schema → testes (unit + integração) com cobertura → SonarQube Cloud (análise *secretless* via OIDC)
→ build da imagem. Actions fixadas por SHA; Dependabot atualiza.
