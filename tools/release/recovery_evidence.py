"""Separate technical recovery decisions for independent external ingress and post-write proof."""
import re
import zipfile

import hosted
import version
from native_evidence import check, operations, authority, manifest_of, installations


def disposition(proof):
    """Verify one acknowledged later mutation against all three observed generations."""
    mutation = proof['mutation']
    before, exposed, active = (mutation[key] for key in ('archive', 'affected', 'active'))
    check(all(re.fullmatch('[a-f0-9]{64}', value) for value in (before, exposed, active))
          and before != exposed and mutation['acknowledged'] is True
          and mutation['operation'] == proof['interruptedOperation']
          and mutation['archiveSha256'] == proof['interruptedReceipt']['RecoverySha256']
          and mutation['receipt'] and mutation['preservedGeneration'] and mutation['writersFenced'] is True
          and mutation['riskShownBeforeRestore'] is True, 'B1 mutation and preservation')
    if active == exposed:
        check(mutation['disposition'] == 'reconciled', 'B1 reconciliation')
    else:
        check(active == before and mutation['disposition'] == 'accepted-loss', 'B1 later writes')
        decision, _ = hosted.approved(mutation['decision'], 'administrator-loss')
        check(decision == dict(purpose='administrator-loss', operation=mutation['operation'],
                               affected=exposed, archive=before, receipt=mutation['receipt']),
              'informed administrator decision')


def independent(kind, reference, context, natives):
    """Owner-reviewed immutable inputs must independently establish the full operation join."""
    metadata = hosted.api(f"actions/artifacts/{hosted.number(reference['id'])}")
    check(metadata['id'] == reference['id'] and metadata['digest'] == reference['digest']
          and metadata['workflow_run']['id'] == reference['run']
          and metadata['workflow_run']['head_sha'] == context['source'], kind + ' provenance')
    producer = hosted.api(f"actions/runs/{hosted.number(reference['run'])}")
    check(producer['repository']['full_name'] == hosted.REPOSITORY and producer['head_sha'] == context['source']
          and producer['conclusion'] == 'success' and producer['path'] == reference['workflow']
          and producer['id'] == reference['run'], kind + ' reviewed producer')
    proof = hosted.download(metadata, kind + '.json')
    check(proof['context'] == context and proof['claim'] == kind and proof['result'] == 'passed', kind)
    platform = proof['platform']
    native = natives[platform]
    owner = native['targetOwner']
    source = authority(native['predecessor'], context['predecessor']['tag'])
    boundary = manifest_of(native['target'], platform)['Sources'][0]
    check(proof['normalFingerprint'] == native['normal']['fingerprint']
          and proof['interruptedOperation'] != native['interruptedOperation']
          and proof['restartVerified'] is True and proof['retainedOwner'] == owner, kind + ' independent execution')
    operations(proof, source, owner, boundary, 2)
    check(proof['ingress'] in ('managed', 'external'), 'ingress mode')
    installations(proof, manifest_of(native['predecessor'], platform), manifest_of(native['target'], platform),
                  proof['ingress'])
    if kind == 'external':
        for key in ('acceptedOperation', 'interruptedOperation'):
            check(proof[key] != native[key], 'managed receipt substituted for external')
        check(proof['restoredReceipt']['RestoreOperation'] != native['restoredReceipt']['RestoreOperation']
              and proof['interruptedReceipt']['RecoveryArchive'] != native['interruptedReceipt']['RecoveryArchive'],
              'external archive or restore reused')
        check(proof['ingress'] == 'external' and proof['writersStopped'] is True and proof['httpsBeforeExposure'] is True
              and proof['policies'] == ['planning', 'closed', 'planning'] and proof['legacyWriteStatus'] == 409,
              'external policy and writer restrictions')
    else:
        disposition(proof)
    return dict(reference=reference, platform=platform, operation=proof['interruptedOperation'],
                restore=proof['restoredReceipt']['RestoreOperation'], accepted=proof['acceptedOperation'])


def evaluate(context, natives, identifier):
    """Preserve each technical outcome for readiness composition, with no release authorization."""
    if context['transition'] != 'replacement':
        return {}
    try:
        body, _ = hosted.approved(identifier, 'recovery')
    except (version.ValidationError, KeyError, ValueError, TypeError) as error:
        return {kind: dict(blocked=f'RECOVERY_APPROVAL unavailable: {error}') for kind in ('external', 'b1')}
    check(body['source'] == context['source'] and body['target'] == context['target'], 'recovery review scope')
    if 'external' in body and 'b1' in body:
        check(body['external']['id'] != body['b1']['id'], 'duplicate recovery authority')
    results = {}
    for kind in ('external', 'b1'):
        try:
            results[kind] = independent(kind, body[kind], context, natives)
        except (version.ValidationError, ValueError, KeyError, TypeError, zipfile.BadZipFile) as error:
            results[kind] = dict(blocked=str(error))
    return results
