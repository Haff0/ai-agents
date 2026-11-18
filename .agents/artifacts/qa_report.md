# QA Review Report: Phase 3.1

## Overview

As the **Senior QA Engineer**, I have reviewed the code implemented in Phase 3.1 against the original BA Specification.

## Review Findings

### 1. MassTransit Integration (Replace InMemoryEventBus)

- **Status:** Partially Verified ✅/⚠️
- **Notes:** `MassTransitEventBus` was properly created and registered in DI, replacing `InMemoryEventBus`. However, the current code in `DependencyInjection.cs` hardcodes `configuration["RabbitMQ:Host"] ?? "localhost"`. We need to ensure that the actual AppSettings or environment variables match this structure.
- **Bug/Edge Case:** If the `IEventBus` is injected into a Singleton service, `IPublishEndpoint` behaves differently depending on MassTransit scoping. Currently, `IEventBus` is registered as a **Singleton** (`services.AddSingleton<IEventBus, MassTransitEventBus>()`). MassTransit's `IPublishEndpoint` is scoped/transient by default. Injecting a scoped `IPublishEndpoint` into a Singleton `MassTransitEventBus` will cause a runtime Dependency Injection exception.

### 2. Redis Integration (Distributed Caching)

- **Status:** Verified ✅
- **Notes:** `RedisCacheService` implements `GetAsync`, `SetAsync`, and `RemoveAsync`. It's correctly registered as a Singleton leveraging `IDistributedCache`.
- **Bug/Edge Case:** The JSON serialization in `SetAsync` and `GetAsync` doesn't handle polymorphic types or reference loops gracefully if complex AI states are saved. This acceptable for now but is a potential edge case.

### 3. MinIO Integration (File Storage)

- **Status:** Verified ✅
- **Notes:** `MinIOFileStorageService` implements bucket creation and `PutObjectAsync`.
- **Bug/Edge Case:** `GetUrlAsync` uses a hardcoded 3600 seconds expiry. This is acceptable per spec. Error handling (e.g., if the file isn't found) is reliant on MinIO's base exceptions.

### 4. Auth & RBAC (Level 1 vs Level 2)

- **Status:** Verified ✅/⚠️
- **Notes:** `CreateWorkRequestHandler` has been updated to check for the `RoleLevel` claim == `Level2_Manager`. `LoginCommandHandler` can issue this claim. `Program.cs` has full JWT validation.
- **Bug/Edge Case:** In `CreateWorkRequestHandler`, reading claims via `_httpContextAccessor.HttpContext?.User` works for HTTP requests. However, if `CreateWorkRequestCommand` is dispatched from a background worker (or RabbitMQ consumer), `HttpContext` will be NULL, causing `roleLevel` to be null and throwing `UnauthorizedAccessException` unconditionally. Since WorkRequests are currently created via the REST API (`WorkRequestsController`), this is acceptable.

## Action Required by Dev

1. **[CRITICAL]** Fix the `IEventBus` DI registration. Change `services.AddSingleton<IEventBus, MassTransitEventBus>();` to `services.AddScoped<IEventBus, MassTransitEventBus>();` or `AddTransient` to avoid capturing scoped `IPublishEndpoint` in a singleton.

## Conclusion

The implementation aligns with the specification, but one critical DI scope bug was identified and needs fixing before final deployment.
