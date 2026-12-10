using SpecGen.Core;

namespace SpecGen.Runtime.Conformance;

/// <summary>
/// 런타임 구현체가 스펙 계약과 운영 규칙을 지키는지 검증하는 재사용 적합성 키트.
/// 각 검사는 새 하네스를 만들고, 끝나면 반드시 StopAsync를 호출한다.
/// </summary>
public static class RuntimeConformanceSuite
{
    public const string Version = "1.0";

    public static async Task<ConformanceReport> RunAsync(
        Func<ConformanceHarness> harnessFactory,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(harnessFactory);

        var checks = new List<ConformanceCheck>();

        async Task CheckAsync(string name, Func<ConformanceHarness, Task> test)
        {
            ConformanceHarness? harness = null;
            try
            {
                harness = harnessFactory();
                await test(harness).ConfigureAwait(false);
                checks.Add(new ConformanceCheck(name, true));
            }
            catch (Exception ex)
            {
                checks.Add(new ConformanceCheck(name, false, $"{ex.GetType().Name}: {ex.Message}"));
            }
            finally
            {
                if (harness is not null)
                {
                    try { await harness.Runtime.StopAsync(CancellationToken.None).ConfigureAwait(false); }
                    catch { /* 정리 실패는 원래 검사 결과를 덮지 않는다. */ }
                }
            }
        }

        await CheckAsync("contract: 모든 스펙 항목 라우팅", async h =>
        {
            foreach (var endpoint in h.Spec.Endpoints)
            {
                AssertEqual(endpoint.Id, h.Runtime.Contract.GetEndpoint(endpoint.Id).Id, $"endpoint {endpoint.Id}");
                AssertTrue(
                    h.Runtime.Contract.TryGetEndpointByRoute(endpoint.Method, endpoint.Path, out _),
                    $"route lookup 실패: {endpoint.Method} {endpoint.Path}");
            }

            foreach (var callback in h.Spec.Callbacks)
                AssertEqual(callback.Id, h.Runtime.Contract.GetCallback(callback.Id).Id, $"callback {callback.Id}");

            await Task.CompletedTask;
        }).ConfigureAwait(false);

        await CheckAsync("outbound: 성공 호출은 1회 전송", async h =>
        {
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);
            AssertTrue(h.Runtime.Health.IsHealthy, "시작 직후 Healthy여야 합니다.");

            var endpoint = FirstEndpoint(h);
            h.Transport.EnqueueResponse(200, new { ok = true });

            var response = await h.Runtime.InvokeAsync(endpoint.Id, new { probe = true }, ct: ct).ConfigureAwait(false);

            AssertEqual(200, response.StatusCode, "status");
            AssertEqual(1, h.Transport.SentRequests.Count, "send count");
            AssertEqual(endpoint.Method, h.Transport.SentRequests[0].Method, "method");
            AssertEqual(endpoint.Path, h.Transport.SentRequests[0].Path, "path");
            AssertTrue(h.Runtime.Metrics.OutboundSucceeded >= 1, "성공 지표");
        }).ConfigureAwait(false);

        await CheckAsync("outbound: 모든 endpoint 호출 성공", async h =>
        {
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);

            foreach (var endpoint in h.Spec.Endpoints)
            {
                var response = await h.Runtime.InvokeAsync(endpoint.Id, ct: ct).ConfigureAwait(false);
                AssertEqual(200, response.StatusCode, $"endpoint {endpoint.Id} status");
            }

            AssertEqual(h.Spec.Endpoints.Count, h.Transport.SentRequests.Count, "send count");
        }).ConfigureAwait(false);

        await CheckAsync("outbound: 일시 실패는 재시도 후 성공", async h =>
        {
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);
            var endpoint = FirstEndpoint(h);

            h.Transport.EnqueueException(new IOException("network reset"));
            h.Transport.EnqueueResponse(200, new { ok = true });

            var response = await h.Runtime.InvokeAsync(endpoint.Id, ct: ct).ConfigureAwait(false);

            AssertEqual(200, response.StatusCode, "status");
            AssertEqual(2, h.Transport.SentRequests.Count, "send count");
            AssertTrue(h.Runtime.Metrics.OutboundRetries >= 1, "재시도 지표");
        }).ConfigureAwait(false);

        await CheckAsync("outbound: 영구 실패는 재시도하지 않음", async h =>
        {
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);
            var endpoint = FirstEndpoint(h);

            h.Transport.EnqueueResponse(400, new { error = "bad request" });

            var response = await h.Runtime.InvokeAsync(endpoint.Id, ct: ct).ConfigureAwait(false);

            AssertEqual(400, response.StatusCode, "status");
            AssertEqual(1, h.Transport.SentRequests.Count, "send count");
            AssertTrue(h.Runtime.Metrics.OutboundFailed >= 1, "실패 지표");
        }).ConfigureAwait(false);

        await CheckAsync("outbound: 타임아웃은 최대 시도 후 실패", async h =>
        {
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);
            var endpoint = FirstEndpoint(h);

            h.Transport.DefaultHandler = async (_, token) =>
            {
                await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                return RuntimeResponse.Ok();
            };

            var error = await AssertThrowsAsync<RuntimeRequestException>(() =>
                h.Runtime.InvokeAsync(
                    endpoint.Id,
                    options: new RuntimeCallOptions { Timeout = TimeSpan.FromMilliseconds(20) },
                    ct: ct)).ConfigureAwait(false);

            AssertEqual(RuntimeFailureKind.Timeout, error.FailureKind, "failure kind");
            AssertEqual(h.Options.RetryPolicy.MaxAttempts, h.Transport.SentRequests.Count, "send count");
        }).ConfigureAwait(false);

        await CheckAsync("outbound: 동일 멱등 키는 1회만 전송", async h =>
        {
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);
            var endpoint = FirstEndpoint(h);
            h.Transport.EnqueueResponse(200, new { ok = true });

            var options = new RuntimeCallOptions { IdempotencyKey = "conformance-idem-1" };
            var first = await h.Runtime.InvokeAsync(endpoint.Id, options: options, ct: ct).ConfigureAwait(false);
            var second = await h.Runtime.InvokeAsync(endpoint.Id, options: options, ct: ct).ConfigureAwait(false);

            AssertEqual(200, first.StatusCode, "first status");
            AssertEqual(200, second.StatusCode, "second status");
            AssertEqual(1, h.Transport.SentRequests.Count, "send count");
            AssertTrue(h.Runtime.Metrics.OutboundIdempotentHits >= 1, "멱등 적중 지표");
        }).ConfigureAwait(false);

        await CheckAsync("callback: 핸들러 미등록 시 스펙 성공 응답 사용", async h =>
        {
            if (h.Spec.Callbacks.Count == 0) return;

            var callback = FirstCallback(h);
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);

            var outcome = await h.Runtime.HandleCallbackAsync(
                callback.Id,
                new { task_id = "T-1" },
                ct: ct).ConfigureAwait(false);

            AssertTrue(outcome.Completed, "완료 여부");
            AssertTrue(!outcome.Duplicate, "중복 아님");
            AssertEqual(200, outcome.StatusCode, "status");

            if (callback.SuccessResponse is { Count: > 0 } expected)
            {
                var body = outcome.Body
                           ?? throw new InvalidOperationException("콜백 응답 본문이 없습니다.");
                foreach (var key in expected.Keys)
                    AssertTrue(body.TryGetProperty(key, out _), $"응답에 '{key}' 키가 없습니다: {body.GetRawText()}");
            }
        }).ConfigureAwait(false);

        await CheckAsync("callback: 모든 callback 기본 응답", async h =>
        {
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);

            foreach (var callback in h.Spec.Callbacks)
            {
                var outcome = await h.Runtime.HandleCallbackAsync(callback.Id, new { }, ct: ct).ConfigureAwait(false);
                AssertTrue(outcome.Completed, $"callback {callback.Id} 완료 여부");
                AssertEqual(200, outcome.StatusCode, $"callback {callback.Id} status");
            }
        }).ConfigureAwait(false);

        await CheckAsync("callback: 동일 멱등 키 중복 억제", async h =>
        {
            if (h.Spec.Callbacks.Count == 0) return;

            var callback = FirstCallback(h);
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);

            var options = new CallbackCallOptions { IdempotencyKey = "conformance-callback-1" };
            var first = await h.Runtime.HandleCallbackAsync(callback.Id, new { task_id = "T-2" }, options, ct)
                .ConfigureAwait(false);
            var second = await h.Runtime.HandleCallbackAsync(callback.Id, new { task_id = "T-2" }, options, ct)
                .ConfigureAwait(false);

            AssertTrue(first.Completed && !first.Duplicate, "첫 콜백은 신규 완료");
            AssertTrue(second.Completed && second.Duplicate, "두 번째 콜백은 중복");
            AssertTrue(h.Runtime.Metrics.CallbackDuplicates >= 1, "중복 지표");
        }).ConfigureAwait(false);

        await CheckAsync("callback: 미정의 콜백은 거부", async h =>
        {
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);
            await AssertThrowsAsync<UnknownCallbackException>(() =>
                h.Runtime.HandleCallbackAsync("__conformance_missing_callback__", new { }, ct: ct))
                .ConfigureAwait(false);
        }).ConfigureAwait(false);

        await CheckAsync("state: 매핑과 '*' 폴백", async h =>
        {
            var exact = h.Spec.StateMapping.FirstOrDefault(s => s.From != "*");
            if (exact is not null)
            {
                var entity = string.IsNullOrWhiteSpace(exact.Entity) ? "task" : exact.Entity;
                AssertEqual(exact.To, h.Runtime.Contract.MapState(entity, exact.From), "exact mapping");
            }

            var fallback = h.Spec.StateMapping.FirstOrDefault(s => s.From == "*");
            if (fallback is not null)
            {
                var entity = string.IsNullOrWhiteSpace(fallback.Entity) ? "task" : fallback.Entity;
                AssertEqual(fallback.To, h.Runtime.Contract.MapState(entity, "__unknown_state__"), "fallback mapping");
            }

            await Task.CompletedTask;
        }).ConfigureAwait(false);

        await CheckAsync("lifecycle: 중지 후 호출 거부", async h =>
        {
            var endpoint = FirstEndpoint(h);
            await h.Runtime.StartAsync(ct).ConfigureAwait(false);
            await h.Runtime.StopAsync(ct).ConfigureAwait(false);

            AssertEqual(RuntimeState.Stopped, h.Runtime.Health.State, "state");
            await AssertThrowsAsync<RuntimeNotStartedException>(() =>
                h.Runtime.InvokeAsync(endpoint.Id, ct: ct)).ConfigureAwait(false);
        }).ConfigureAwait(false);

        return new ConformanceReport(Version, checks);
    }

    private static EndpointDef FirstEndpoint(ConformanceHarness harness) =>
        harness.Spec.Endpoints.FirstOrDefault()
        ?? throw new InvalidOperationException("적합성 테스트에는 최소 1개의 endpoint가 필요합니다.");

    private static CallbackDef FirstCallback(ConformanceHarness harness) =>
        harness.Spec.Callbacks.FirstOrDefault()
        ?? throw new InvalidOperationException("적합성 테스트에는 최소 1개의 callback이 필요합니다.");

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void AssertEqual<T>(T expected, T actual, string what)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{what}: expected={expected}, actual={actual}");
    }

    private static async Task<T> AssertThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (T expected)
        {
            return expected;
        }
        catch (Exception other)
        {
            throw new InvalidOperationException(
                $"예상 예외 {typeof(T).Name}, 실제 {other.GetType().Name}: {other.Message}",
                other);
        }

        throw new InvalidOperationException($"예상 예외 {typeof(T).Name}가 발생하지 않았습니다.");
    }
}
