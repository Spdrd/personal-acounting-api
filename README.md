# personal-acounting-api

API en .NET 10 y PostgreSQL para el proyecto de contabilidad personal.

## Desplegar con Docker

El `.env` define la base de datos, las claves y los dominios permitidos. Si no existe, copia
`.env.example` como `.env` y completa los valores.

```
docker build -t personal-acounting-api .
docker run -d --name personal-acounting-api --restart unless-stopped --env-file .env -p 127.0.0.1:5080:8080 personal-acounting-api
```

Comprueba http://localhost:5080/health. PostgreSQL debe existir aparte, con sus tablas creadas.
En Linux, añade `--add-host host.docker.internal:host-gateway` si la base está en el mismo equipo.

## Configuración sin Docker

| Clave | Uso |
|---|---|
| `ConnectionStrings:Default` | Conexión a PostgreSQL: `Host=...;Database=...` o `postgresql://usuario:clave@host:5432/base` |
| `ApiKeys:Frontend`, `ApiKeys:N8n` | Una clave por cliente, de 32 caracteres o más. Quitar una la revoca |
| `Jwt:Key` | Firma los tokens, 32 bytes o más. Cambiarla invalida los tokens de acceso |
| `Cors:AllowedOrigins` | Dominios web permitidos |
| `RateLimiting:*` | Peticiones por minuto e IP: 120 en general y 10 en `/auth` |

En desarrollo se leen de `src/PersonalAcounting.Api/appsettings.Local.json`, que git ignora:

```json
{
  "ConnectionStrings": { "Default": "Host=localhost;Port=5432;Database=personal_acounting;Username=postgres;Password=..." },
  "ApiKeys": { "Frontend": "...", "N8n": "..." },
  "Jwt": { "Key": "..." },
  "Cors": { "AllowedOrigins": ["http://localhost:3000"] }
}
```

Fuera de desarrollo, usa variables de entorno: `ApiKeys__Frontend`, `Jwt__Key`, `Cors__AllowedOrigins`, etc.

## Base de datos

Ejecuta en orden los scripts de la carpeta `database` del repositorio principal: `ddl.sql` y
`seed.sql`. Para empezar de cero, ejecuta antes `drop_all.sql`, que borra todos los datos. La API no crea ni modifica tablas.

## Ejecutar

```
dotnet run --project src/PersonalAcounting.Api
```

Escucha en http://localhost:5080. En desarrollo, el contrato OpenAPI está en `/openapi/v1.json`.

## Acceso

Todas las peticiones llevan `X-Api-Key`. Salvo registro, login, refresh y logout, también llevan
`Authorization: Bearer <accessToken>`.

- La API key identifica a la aplicación, no protege datos: se puede extraer de un frontend.
- El token de acceso dura 15 minutos. `POST /api/v1/auth/refresh` lo renueva y entrega un refresh
  token nuevo; el anterior deja de servir. Reutilizar uno viejo cierra la sesión, salvo que
  su reemplazo siga sin usar (la respuesta se perdió). El cliente debe hacer un solo refresh a la vez.
- Guarda el refresh token en el almacén seguro del sistema (Keychain, Keystore...).

## Rutas (`/api/v1`)

| Ruta | Operaciones |
|---|---|
| `/auth` | `register`, `login`, `refresh`, `logout`, `me` |
| `/catalogs` | `transaction-types`, `payment-frecuencies`, `currencies` |
| `/transactions` | CRUD con filtros y paginación. Repetir un `externalId` devuelve el registro existente |
| `/pockets` | CRUD con saldo, y `/{id}/movements` para apartar (+) o liberar (-) |
| `/recurrent-payments` | CRUD, y `/{id}/pay` para registrar el gasto y avanzar la fecha |
| `/budgets` | CRUD, uno por mes y moneda |
| `/summary?month=2026-12-01` | Ingresos, gastos, presupuesto y saldos por moneda |

Los montos son enteros en la unidad mínima de la moneda: 10,50 USD = 1050.

## Producción

Publica la API solo detrás de HTTPS: la API no lo fuerza. Detrás de un proxy, pon
`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` en `.env`; si no, el límite por IP contará a todos como un solo cliente.
