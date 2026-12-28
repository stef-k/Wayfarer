using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Wayfarer.Models;

namespace Wayfarer.Services.TripMetadataReceipts;

/// <summary>Lifecycle permits and transaction ownership over the shared Trip receipt ledger.</summary>
internal sealed class TripLifecycleOperations(ApplicationDbContext db, TripMetadataProofs proofs,
    string subject, string adapter, string kind, Func<ApplicationUser, CancellationToken, Task<bool>> credential,
    IDbContextFactory<ApplicationDbContext> contexts)
{
    private readonly TripMetadataReceiptStore _store = new(db);

    /// <summary>Issues a scoped permit without allocating domain objects or reserving execution.</summary>
    internal async Task<Dictionary<string, object?>> IssueAsync(byte[] body, Func<Guid?[], CancellationToken, Task> eligibility,
        CancellationToken token)
    {
        var request = TripLifecycleWire.ReadObject(body, "contract", "requestDigest", "scope", "replacementCheck");
        var check = TripReplacement.CheckRequested(request, kind);
        var digest = TripLifecycleWire.ReadString(request, "requestDigest");
        if (TripLifecycleWire.ReadString(request, "contract") != TripLifecycleWire.Contract
            || !TripMetadataIdentity.IsDigest(digest) || !request.TryGetProperty("scope", out var scope)
            || scope.ValueKind != JsonValueKind.Array || scope.GetArrayLength() > 2)
            throw TripLifecycleWire.Invalid();
        var ids = scope.EnumerateArray().Select(value => value.ValueKind switch
        {
            JsonValueKind.Null => (Guid?)null,
            JsonValueKind.String => TripLifecycleWire.ScopeId(TripLifecycleWire.DecodeString(value)),
            _ => throw TripLifecycleWire.Invalid()
        }).ToArray();
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        await RequireActiveAsync(token);
        await eligibility(ids, token);
        var sample = await _store.AdmissionAsync(token);
        if (sample.Now < sample.Cutoff) throw TripMetadataOperations.Unavailable();
        var identity = new TripMetadataIdentity(TripLifecycleWire.Contract, subject, adapter, kind,
            Guid.Empty, digest, Guid.NewGuid(), sample.Now.AddMinutes(15))
        {
            LifecycleScope = JsonSerializer.Serialize(ids)
        };
        var result = identity.Envelope();
        if (check) result.Add("replacementCheck", 1);
        result.Add("proof", proofs.Protect(identity, sample.Authority));
        await tx.CommitAsync(token);
        return result;
    }

    /// <summary>Checks incoming correlation against the authenticated adapter and current database authority.</summary>
    internal async Task<TripMetadataPermit> VerifyAsync(string proof, Guid? operation, CancellationToken token)
    {
        var sample = await _store.AdmissionAsync(token);
        var identity = proofs.Verify(proof, sample.Authority);
        if (identity.Contract != TripLifecycleWire.Contract || identity.SubjectId != subject || identity.Adapter != adapter
            || identity.Kind != kind || identity.LifecycleScope == null || operation.HasValue && identity.OperationId != operation)
            throw new TripMetadataMutationRejected(409, "trip-attempt-mismatch", "The Trip permit does not match this request.");
        return new(identity, sample.Authority);
    }

    /// <summary>Matches exact effect-bearing inputs before entering the writer.</summary>
    internal void RequireInput(TripMetadataPermit permit, Guid?[] scope, string shape, params byte[][] input)
    {
        if (JsonSerializer.Serialize(scope) != permit.Identity.LifecycleScope)
            throw new TripMetadataMutationRejected(409, "trip-attempt-mismatch", "The Trip permit does not match this request.");
        if (TripLifecycleWire.Digest(kind, adapter, subject, shape, scope, input) != permit.Identity.RequestDigest)
            throw new TripMetadataMutationRejected(409, "trip-attempt-digest-mismatch", "The submitted input does not match the Trip permit.");
    }

    /// <summary>Reads exact retained evidence without using the original writer or requiring a live target.</summary>
    internal async Task<TripMetadataEvidence> ObserveAsync(TripMetadataPermit permit, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        try { return await ObserveFencedAsync(permit, null, budget.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && budget.IsCancellationRequested)
        {
            throw TripMetadataOperations.Unavailable();
        }
    }

    /// <summary>Commits the writer and its projection under the same advisory fence and transaction.</summary>
    internal async Task<(TripMetadataEvidence Evidence, bool Committed)> ExecuteAsync(TripMetadataPermit permit,
        IsolationLevel isolation, Func<CancellationToken, Task<TripLifecycleResult>> apply, CancellationToken token)
    {
        try
        {
            var execution = await ExecuteFencedAsync(permit, isolation, apply, token);
            return execution ?? (await ObserveAsync(permit, token), false);
        }
        catch (TripLifecycleTransactionAborted aborted)
        {
            return (await ObserveFencedAsync(permit, aborted.Rejection, token), false);
        }
    }

    /// <summary>Checks a prior winner outside higher-isolation snapshots and commits only after final admission.</summary>
    private async Task<(TripMetadataEvidence, bool)?> ExecuteFencedAsync(TripMetadataPermit permit,
        IsolationLevel isolation, Func<CancellationToken, Task<TripLifecycleResult>> apply, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(isolation, token);
        var id = permit.Identity.OperationId;
        if (!await _store.FenceAsync(subject, id, wait: false, token)) return null;
        var committing = false;
        try
        {
            var (sample, prior) = await ReadCurrentAsync(permit, isolation, readReceipt: true, token);
            if (prior != null || IsClosed(permit, sample))
            {
                await RequireActiveAsync(token);
                var (current, _) = await ReadCurrentAsync(permit, isolation, readReceipt: false, token);
                return (prior ?? TripMetadataOperations.Observation(true, current, permit.Identity.ExecuteBeforeUtc), false);
            }
            var result = await apply(token);
            var evidence = await RecordResultAsync(permit, isolation, result, token);
            committing = true;
            await tx.CommitAsync(token);
            return (evidence, true);
        }
        catch (TripMetadataMutationRejected rejection) when (!committing && rejection.Status is 400 or 403 or 404 or 409 or 422
            && rejection.Code != "trip-attempt-mismatch")
        {
            await RollBackAsync(tx, rejection);
            throw new TripLifecycleTransactionAborted(rejection);
        }
        catch (Exception error) when (!committing && permit.Identity.Contract != ActiveTripChange.Contract
            && CheckedCreationService.IsUnappliedContention(error))
        {
            await RollBackAsync(tx, error);
            throw new TripLifecycleTransactionAborted(new(409, "mutation-contention", "Trip state changed while saving."), error);
        }
        catch (Exception error) when (!committing)
        {
            await RollBackAsync(tx, error);
            throw;
        }
    }

    /// <summary>Revalidates the live credential and lets a synchronized winner supersede a confirmed rollback.</summary>
    private async Task<TripMetadataEvidence> ObserveFencedAsync(TripMetadataPermit permit,
        TripMetadataMutationRejected? refusal, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        var id = permit.Identity.OperationId;
        var owned = await _store.FenceAsync(subject, id, wait: false, token);
        await RequireActiveAsync(token);
        var (sample, prior) = await ReadCurrentAsync(permit, IsolationLevel.ReadCommitted, owned, token);
        if (prior != null) return prior;
        if (!owned || refusal == null || IsClosed(permit, sample) || refusal.Code == "trip-attempt-window-closed")
            return TripMetadataOperations.Observation(owned, sample, permit.Identity.ExecuteBeforeUtc);
        var evidence = await RecordAsync(permit, sample, new("terminalUnapplied", "unapplied", false)
        {
            Code = refusal.Code, LifecycleStatus = refusal.Status
        }, token);
        await tx.CommitAsync(token);
        return evidence;
    }

    /// <summary>Performs locked credential admission at the appropriate domain boundary.</summary>
    internal Task RequireActiveAsync(CancellationToken token) =>
        TripMetadataOperations.RequireActiveAsync(db, subject, credential, token);

    /// <summary>Reads one manifest page with the current locked credential, receipt and operation fence.</summary>
    internal async Task<byte[]> ReadPageAsync(TripMetadataPermit permit, int page, CancellationToken token)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(token);
        budget.CancelAfter(TimeSpan.FromSeconds(3));
        try { return await ReadPageFencedAsync(permit, page, budget.Token); }
        catch (OperationCanceledException) when (!token.IsCancellationRequested && budget.IsCancellationRequested)
        {
            throw TripMetadataOperations.Unavailable();
        }
    }

    /// <summary>Does not query effect bytes until the enclosing receipt and active actor have been confirmed.</summary>
    private async Task<byte[]> ReadPageFencedAsync(TripMetadataPermit permit, int page, CancellationToken token)
    {
        await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, token);
        if (!await _store.FenceAsync(subject, permit.Identity.OperationId, wait: false, token))
            throw TripMetadataOperations.Unavailable();
        await RequireActiveAsync(token);
        var (_, evidence) = await ReadCurrentAsync(permit, IsolationLevel.ReadCommitted, readReceipt: true, token);
        if (evidence?.Manifest is not { } manifest || page >= manifest.PageCount || page < 0)
            throw new TripMetadataMutationRejected(404, "trip-effect-page-unavailable", "This Trip effect page is unavailable.");
        return await new TripLifecyclePages(db).ReadAsync(permit.Identity, page, token)
            ?? throw TripMetadataOperations.Unavailable();
    }

    /// <summary>Commits effects inline or alongside the parent receipt as immutable ordered pages.</summary>
    private async Task<TripMetadataEvidence> RecordResultAsync(TripMetadataPermit permit, IsolationLevel isolation,
        TripLifecycleResult result, CancellationToken token)
    {
        var projection = JsonSerializer.SerializeToElement(result.Result, JsonSerializerOptions.Web);
        var effects = result.Effects;
        TripLifecycleManifest? manifest = null;
        byte[][]? pages = null;
        if (effects is { Count: > TripLifecyclePages.RowsPerPage })
        {
            pages = effects.Chunk(TripLifecyclePages.RowsPerPage)
                .Select(rows => JsonSerializer.SerializeToUtf8Bytes(rows, JsonSerializerOptions.Web)).ToArray();
            manifest = new(1, pages.Length, effects.Count, TripLifecyclePages.Digest(pages));
        }
        else if (effects != null)
        {
            var properties = projection.EnumerateObject().ToDictionary(p => p.Name, p => p.Value);
            properties.Add("effects", JsonSerializer.SerializeToElement(effects, JsonSerializerOptions.Web));
            projection = JsonSerializer.SerializeToElement(properties);
        }
        await RequireActiveAsync(token);
        var (completion, _) = await ReadCurrentAsync(permit, isolation, readReceipt: false, token);
        permit.RequireOpen(completion);
        var state = result.Applied ? "applied" : "checkedNoOp";
        var evidence = await RecordAsync(permit, completion, new(state, state, false)
        {
            Result = projection, Manifest = manifest
        }, token);
        if (pages != null) await new TripLifecyclePages(db).SaveAsync(permit.Identity, pages, token);
        return evidence;
    }

    /// <summary>Uses the shared ledger and at least 30 days of retention after the fixed window or completion.</summary>
    private async Task<TripMetadataEvidence> RecordAsync(TripMetadataPermit permit, TripMetadataAdmission completion,
        TripMetadataEvidence evidence, CancellationToken token)
    {
        var identity = permit.Identity;
        await _store.RecordAsync(identity, permit.Authority, evidence with
        {
            CompletedAtUtc = completion.Now,
            ReceiptRetainUntilUtc = (completion.Now > identity.ExecuteBeforeUtc ? completion.Now : identity.ExecuteBeforeUtc).AddDays(30)
        }, token);
        return await _store.ReadAsync(identity, permit.Authority, token) ?? throw TripMetadataOperations.Unavailable();
    }

    /// <summary>High isolation may pin a snapshot during fence acquisition itself.</summary>
    private async Task<(TripMetadataAdmission Sample, TripMetadataEvidence? Prior)> ReadCurrentAsync(
        TripMetadataPermit permit, IsolationLevel isolation, bool readReceipt, CancellationToken token)
    {
        await using var fresh = isolation == IsolationLevel.ReadCommitted ? null : await contexts.CreateDbContextAsync(token);
        var store = fresh == null ? _store : new TripMetadataReceiptStore(fresh);
        var sample = await store.AdmissionAsync(token);
        permit.RequireCurrent(sample);
        return (sample, readReceipt ? await store.ReadAsync(permit.Identity, permit.Authority, token) : null);
    }

    /// <summary>Recognizes both elapsed admission boundaries without deciding past effects from the clock.</summary>
    private static bool IsClosed(TripMetadataPermit permit, TripMetadataAdmission sample) =>
        sample.Now >= permit.Identity.ExecuteBeforeUtc || sample.Cutoff >= permit.Identity.ExecuteBeforeUtc;

    /// <summary>Only a confirmed rollback can be followed by terminal refusal recording.</summary>
    private static async Task RollBackAsync(IDbContextTransaction tx, Exception error)
    {
        try { await tx.RollbackAsync(CancellationToken.None); }
        catch (Exception cleanup) { throw new AggregateException("Trip execution and rollback both failed.", error, cleanup); }
    }

    /// <summary>Confirmed abort requiring a fresh fence and authority check before reporting.</summary>
    private sealed class TripLifecycleTransactionAborted(TripMetadataMutationRejected rejection, Exception? cause = null)
        : Exception("The Trip lifecycle transaction rolled back.", cause ?? rejection)
    {
        internal TripMetadataMutationRejected Rejection => rejection;
    }
}
