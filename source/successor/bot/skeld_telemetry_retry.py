from __future__ import annotations

"""Retry transient partially-published Skeld/task telemetry frames."""

import time
import skeld_navigation as nav

RETRY_ATTEMPTS = 8
RETRY_DELAY_SECONDS = 0.05
TRANSIENT_MESSAGE = "Enhanced map/player telemetry is missing."

_original_require_skeld_state = nav.SkeldNavigator._require_skeld_state

_seen_task_telemetry = False
_seen_task_target_telemetry = False


def _remember_layers(state: dict) -> None:
    global _seen_task_telemetry
    global _seen_task_target_telemetry

    bridge = state.get("bridge") or {}

    if int(bridge.get("taskTelemetryVersion", 0)) >= 1:
        _seen_task_telemetry = True

    if int(bridge.get("taskTargetTelemetryVersion", 0)) >= 1:
        _seen_task_target_telemetry = True


def _missing_previously_seen_layer(state: dict) -> str | None:
    bridge = state.get("bridge") or {}

    if (
        _seen_task_telemetry
        and int(bridge.get("taskTelemetryVersion", 0)) < 1
    ):
        return "taskTelemetryVersion"

    if (
        _seen_task_target_telemetry
        and int(bridge.get("taskTargetTelemetryVersion", 0)) < 1
    ):
        return "taskTargetTelemetryVersion"

    return None


def _require_skeld_state_with_retry(
    self: nav.SkeldNavigator,
    require_movement: bool = True,
) -> dict:
    last_error: RuntimeError | None = None
    last_partial_state: dict | None = None
    last_missing_layer: str | None = None

    for attempt in range(RETRY_ATTEMPTS):
        try:
            state = _original_require_skeld_state(
                self,
                require_movement=require_movement,
            )
        except RuntimeError as exc:
            if TRANSIENT_MESSAGE not in str(exc):
                raise

            last_error = exc
            if attempt + 1 < RETRY_ATTEMPTS:
                time.sleep(RETRY_DELAY_SECONDS)
                continue
            raise

        missing_layer = _missing_previously_seen_layer(state)

        if missing_layer is None:
            _remember_layers(state)
            return state

        last_partial_state = state
        last_missing_layer = missing_layer

        if attempt + 1 < RETRY_ATTEMPTS:
            time.sleep(RETRY_DELAY_SECONDS)
            continue

    if last_error is not None:
        raise last_error

    if last_partial_state is not None:
        return last_partial_state

    raise RuntimeError(
        "Telemetry retry exhausted without a state "
        f"(last missing layer: {last_missing_layer})"
    )


def install() -> None:
    if (
        nav.SkeldNavigator._require_skeld_state
        is not _require_skeld_state_with_retry
    ):
        nav.SkeldNavigator._require_skeld_state = (
            _require_skeld_state_with_retry
        )


install()

import skeld_route_layout_v5
skeld_route_layout_v5.apply()

import skeld_navigation_smoothing
skeld_navigation_smoothing.install()

# v6 strict-room post-rescan compatibility hotfix.
import skeld_strict_retry_fix
skeld_strict_retry_fix.install()
