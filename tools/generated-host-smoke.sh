#!/usr/bin/env bash
set -euo pipefail

# 생성된 미들웨어가 SpecGen.Runtime에 실제로 연결되는지 검증한다.
# 1) 최소 REST 스펙 생성 → RuntimeHost/GeneratedApiClient/콜백 디스패처 생성
# 2) 생성 파일 + 런타임 프로젝트를 임시 .csproj로 컴파일
# 3) 생성된 RuntimeHost를 실제 실행해 HTTP callback 수신 + SQLite 멱등 중복 억제 확인

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
TMP="$(cd "$(mktemp -d "${TMPDIR:-/tmp}/specgen-host-smoke.XXXXXX")" && pwd -P)"
if [[ "${KEEP_TMP:-0}" != "1" ]]; then
  trap 'rm -rf "$TMP"' EXIT
else
  echo "임시 디렉터리 보존: $TMP"
fi

SPEC="$TMP/host-smoke.middleware-spec.json"
OUT="$TMP/generated"

cat > "$SPEC" <<'JSON'
{
  "specVersion": "1.0",
  "meta": {
    "vendorName": "HostSmoke",
    "systemName": "Host Smoke ACS",
    "specDocVerified": true,
    "projectName": "HostSmoke_Middleware",
    "rootNamespace": "HostSmoke.Middleware"
  },
  "channels": {
    "restClient": {
      "enabled": true,
      "baseUrl": "http://127.0.0.1:1",
      "auth": { "kind": "none" },
      "commFailureThreshold": 3
    },
    "restListener": {
      "enabled": true,
      "port": 0,
      "alwaysCloseResponse": true
    }
  },
  "endpoints": [
    {
      "id": "Ping",
      "method": "POST",
      "path": "/ping",
      "requestModel": "PingRequest",
      "responseModel": "AckResponse"
    }
  ],
  "callbacks": [
    {
      "id": "Feedback",
      "method": "POST",
      "path": "/callback/feedback",
      "requestModel": "FeedbackRequest",
      "successResponse": { "code": 200, "msg": "success" }
    }
  ],
  "models": [
    {
      "name": "PingRequest",
      "kind": "request",
      "properties": [
        { "name": "id", "jsonName": "id", "type": "string" }
      ]
    },
    {
      "name": "FeedbackRequest",
      "kind": "request",
      "properties": [
        { "name": "id", "jsonName": "id", "type": "string" }
      ]
    },
    {
      "name": "AckResponse",
      "kind": "response",
      "properties": [
        { "name": "ok", "type": "bool" }
      ]
    }
  ],
  "persistence": {
    "provider": "sqlite",
    "tables": []
  }
}
JSON

dotnet run -c Release \
  --project "$ROOT/generator/SpecGen/SpecGen.csproj" \
  -- "$SPEC" "$OUT"

test -f "$OUT/Middleware/Hosting/RuntimeHost.cs"
test -f "$OUT/Middleware/Hosting/GeneratedApiClient.cs"
test -f "$OUT/Middleware/Hosting/ProcessLogicCallbackHandler.cs"

cat > "$OUT/GeneratedHostSmoke.csproj" <<EOF
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net10.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="Program.cs" />
    <Compile Include="Middleware/Shared/**/*.cs" />
    <Compile Include="Middleware/Application/ProcessLogic.cs" />
    <Compile Include="Middleware/Hosting/**/*.cs" />
    <None Include="middleware-spec.json" CopyToOutputDirectory="PreserveNewest" />
  </ItemGroup>
  <ItemGroup>
    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
    <ProjectReference Include="$ROOT/generator/SpecGen.Runtime/SpecGen.Runtime.csproj" />
  </ItemGroup>
</Project>
EOF

cp "$SPEC" "$OUT/middleware-spec.json"

cat > "$OUT/Program.cs" <<'CS'
using System.Net;
using System.Text;
using HostSmoke.Middleware;

var specPath = Path.Combine(AppContext.BaseDirectory, "middleware-spec.json");
var dbPath = Path.Combine(Path.GetTempPath(), $"specgen-host-smoke-{Guid.NewGuid():N}.db");

try
{
    await using var host = RuntimeHost.Create(specPath, new RuntimeHostOptions
    {
        EnableCallbackHost = true,
        CallbackHost = "127.0.0.1",
        CallbackPort = 0,
        SqliteDatabasePath = dbPath,
    });

    await host.StartAsync();
    if (string.IsNullOrWhiteSpace(host.CallbackBaseUrl))
        throw new InvalidOperationException("callback host base URL is empty");

    using var client = new HttpClient();

    static HttpRequestMessage Request(string url)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent("{\"id\":\"smoke-1\"}", Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("Idempotency-Key", "callback-smoke-1");
        return request;
    }

    using var first = await client.SendAsync(Request($"{host.CallbackBaseUrl}/callback/feedback"));
    var firstBody = await first.Content.ReadAsStringAsync();
    if (first.StatusCode != HttpStatusCode.OK || !firstBody.Contains("success"))
        throw new InvalidOperationException($"first callback failed: {(int)first.StatusCode} {firstBody}");

    using var duplicate = await client.SendAsync(Request($"{host.CallbackBaseUrl}/callback/feedback"));
    var duplicateBody = await duplicate.Content.ReadAsStringAsync();
    if (duplicate.StatusCode != HttpStatusCode.OK || !duplicateBody.Contains("success"))
        throw new InvalidOperationException($"duplicate callback failed: {(int)duplicate.StatusCode} {duplicateBody}");
    if (!duplicate.Headers.TryGetValues("X-Idempotent-Replay", out var replay) || replay.Single() != "true")
        throw new InvalidOperationException("duplicate callback was not marked X-Idempotent-Replay");

    if (host.Metrics.CallbackRequests < 2 || host.Metrics.CallbackDuplicates < 1)
        throw new InvalidOperationException("runtime callback metrics were not updated");

    await host.StopAsync();
    Console.WriteLine("✓ generated RuntimeHost callback + SQLite idempotency E2E");
}
finally
{
    foreach (var suffix in new[] { "", "-wal", "-shm" })
    {
        try { File.Delete(dbPath + suffix); } catch { }
    }
}
CS

dotnet run -c Release --project "$OUT/GeneratedHostSmoke.csproj"
