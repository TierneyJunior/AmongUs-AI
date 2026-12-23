from __future__ import annotations

"""Legacy strict-target API compatibility through the mandatory fair route.

The old post-rescan implementation is retired. This alias neither retries a
movement attempt nor reintroduces live geometry under a different import order.
"""

import skeld_navigation as nav


def _strict_world_target_method(
    self: nav.SkeldNavigator,
    target,
    label,
    *,
    retry=False,
):
    # Compatibility entry uses the same mandatory fair boundary, not a scan.
    return self._navigate_world_target(target, label, retry=False)


def install() -> None:
    cls = nav.SkeldNavigator

    if getattr(cls, "_ehr_strict_retry_hotfix_v1", False):
        return

    cls._strict_world_target = _strict_world_target_method
    cls._ehr_strict_retry_hotfix_v1 = True


install()
