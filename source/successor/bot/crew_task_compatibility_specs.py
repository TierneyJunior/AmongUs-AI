"""Closed source-audited task-only specs, never global addon/objective promotion.

Every additional entry requires its own pinned source/effects/configuration review.
No role catalog, runtime source enumeration, wildcard or default admission.
"""
from types import MappingProxyType

# enum value, source contract, configuration basis, exact source type.
PROFILES=MappingProxyType({
    'Listener':(566,'ehr-singleton-listener-ordinary-task-compatibility-v1',
        'runtime-whisper-options-not-task-options','EHR.Roles.Listener'),
    'Glow':(554,'ehr-singleton-glow-ordinary-task-compatibility-v1',
        'spawn-only-no-runtime-task-options','EHR.Roles.Glow'),
    'Compelled':(526,'ehr-singleton-compelled-ordinary-task-compatibility-v1',
        'spawn-only-no-runtime-task-options','EHR.Roles.Compelled'),
    'Onbound':(583,'ehr-singleton-onbound-ordinary-task-compatibility-v1',
        'runtime-guess-options-not-task-options','EHR.Roles.Onbound'),
    'Talkative':(605,'ehr-singleton-talkative-ordinary-task-compatibility-v1',
        'runtime-chat-options-not-task-options','EHR.Roles.Talkative'),
    'Fool':(551,'ehr-singleton-fool-seven-ordinary-task-compatibility-v1',
        'spawn-only-seven-ordinary-task-filter','EHR.Roles.Fool'),
})
