// Public match observations only. A result screen doesn't certify a rule set.
;(() => {
  const maps = ['The Skeld', 'MIRA HQ', 'Polus', 'Dleks', 'The Airship', 'The Fungle',
    'Submerged', 'LevelImposter', 'Another custom map']
  const modes = {
    Standard: ['Standard', 'Task routes, reports and meetings. Try one Impostor and three guests for a first game.'],
    SoloPVP: ['Solo PVP', 'Fight for the most eliminations before the clock runs out.'],
    FFA: ['Free For All', 'Stay alive. Watch for opponents as you move around the map.'],
    StopAndGo: ['Stop and Go', 'Follow the signals. A red light can stop movement in just one direction.'],
    HotPotato: ['Hot Potato', 'Pass the potato to another player before time runs out.'],
    HideAndSeek: ['Hide and Seek', 'Avoid the seeker while finishing your tasks. Choose this inside EHR’s Classic lobby.'],
    Speedrun: ['Speedrun', 'Finish a task to buy more time on the clock.'],
    CaptureTheFlag: ['Capture the Flag', 'Run to the other team’s flag and carry it back to your own base.'],
    NaturalDisasters: ['Natural Disasters', 'Watch the warnings and look for a safe place to stand.'],
    RoomRush: ['Room Rush', 'Reach the room named on the screen before the countdown ends.'],
    KingOfTheZones: ['King of the Zones', 'Hold the marked room for points. Watch for the next zone.'],
    Quiz: ['Quiz', 'Choose your answer by entering a room. The built-in model can try its own answer.'],
    TheMindGame: ['The Mind Game', 'Watch the bidding, keep track of your case and choose your vote.'],
    BedWars: ['Bed Wars', 'Break rival beds after the grace period. Protect your own team’s bed to keep respawning.'],
    Deathrace: ['Deathrace', 'Race through the checkpoints in order. Taking a shortcut through another room can knock you out.'],
    Mingle: ['Mingle', 'Match the number shown for each room. One player too many can cost the whole group.'],
    Snowdown: ['Snowdown', 'Land hits and use Pet outside the shop to trade 20 coins for a point. No shop on your map? Set the coin limit to 20 in EHR before you start.'],
    DoomTag: ['Doom Tag', 'Watch who is marked and keep your distance until it’s your turn to chase.']
  }
  const finished = {
    "BedWars": {
      "0": 3,
      "1": 3,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7
    },
    "CaptureTheFlag": {
      "0": 5,
      "1": 6,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7
    },
    "Deathrace": {
      "0": 5,
      "1": 7,
      "2": 7,
      "3": 3,
      "4": 3,
      "5": 7,
      "6": 7
    },
    "DoomTag": {
      "0": 5,
      "1": 3,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 5
    },
    "FFA": {
      "0": 7,
      "1": 3,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 5
    },
    "HideAndSeek": {
      "0": 3,
      "1": 3,
      "2": 5,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 5
    },
    "HotPotato": {
      "0": 5,
      "1": 3,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 5
    },
    "KingOfTheZones": {
      "0": 3,
      "1": 3,
      "2": 3,
      "3": 5,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 5
    },
    "Mingle": {
      "0": 3,
      "1": 3,
      "2": 7,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 5
    },
    "NaturalDisasters": {
      "0": 3,
      "1": 5,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "7": 5
    },
    "Quiz": {
      "0": 3,
      "1": 5,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7
    },
    "RoomRush": {
      "0": 3,
      "1": 3,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 7
    },
    "Snowdown": {
      "0": 7,
      "1": 3,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 5
    },
    "SoloPVP": {
      "0": 5,
      "1": 3,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 5
    },
    "Speedrun": {
      "0": 3,
      "1": 3,
      "2": 5,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 5
    },
    "Standard": {
      "0": 6,
      "1": 7,
      "2": 14,
      "3": 3,
      "4": 14,
      "5": 7,
      "6": 14,
      "7": 5
    },
    "StopAndGo": {
      "0": 3,
      "1": 3,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 7
    },
    "TheMindGame": {
      "0": 3,
      "1": 6,
      "2": 3,
      "3": 3,
      "4": 3,
      "5": 3,
      "6": 7,
      "7": 14
    }
  }
  const retry = []
  const byId = id => document.getElementById(id)
  const map = byId('ship-select')
  const mode = byId('mode-select')
  maps.forEach((name, id) => map.add(new Option(name, String(id))))
  Object.entries(modes).forEach(([id, [name]]) => mode.add(new Option(name, id)))
  const args = new URLSearchParams(globalThis.location?.search || '')
  const ship = args.getAll('map')
  const game = args.getAll('mode')
  if (ship.length === 1 && game.length === 1 && maps.some((_, i) => ship[0] === String(i)) &&
      Object.hasOwn(modes, game[0])) {
    map.value = ship[0]
    mode.value = game[0]
  }
  function update() {
    const id = Number(map.value)
    const rule = mode.value
    const [label, goal] = modes[rule]
    const count = finished[rule]?.[id] || 0
    const disabled = id === 6 && rule === 'NaturalDisasters' ||
      id === 7 && ['CaptureTheFlag', 'Quiz', 'BedWars', 'Deathrace'].includes(rule)
    byId('mode-title').textContent = label + ' • ' + maps[id]
    const boarding = {
      Quiz: 'Pick Upper Deck to reach the answer rooms.',
      Deathrace: 'Choose Upper Deck for the starting line.',
      CaptureTheFlag: 'Pick Lower Deck. The yellow flag is near Electrical even if the game says Communications.',
      BedWars: 'Pick Lower Deck to reach the beds.'
    }
    const hint = disabled ? '' : id === 6 ? boarding[rule] || 'Pick a deck when the boarding screen opens.' :
      id === 7 ? 'Stand near the blue crate and press Use to see installed levels. The lobby may say Random Custom Map.' : ''
    byId('mode-rule').textContent = hint ? hint + ' ' + goal : goal
    let evidence = 'Experimental. We haven’t confirmed a completed match with this pairing yet.'
    const stationary = rule === 'TheMindGame'
    if (count) evidence = 'In a 1.1 test, ' + count + (count === 1 ? ' AI guest' : ' AI guests') +
      (stationary ? ' reached the results screen. We confirmed selections by the group. This mode keeps players in place.' :
        ' moved and reached the results screen. Some actions may still fail.')
    if (retry.includes(rule + '/' + id)) {
      evidence = count ? evidence + ' A later attempt was incomplete.' :
        (stationary ? 'Experimental. We still need a confirmed selection and a result for every guest in the same round.' :
          'Experimental. We tried this combination, but the guests didn’t all move and reach the results together.')
    }
    if (id >= 6) {
      const test = id === 7 ? 'Results cover our own test layouts. Your level may behave differently. ' : ''
      evidence = 'Needs a compatible map installed separately. ' + (count || retry.includes(rule + '/' + id)
        ? test + evidence
        : 'Unverified in live play. Try one guest first. Custom tasks and special travel can require extra support.')
    }
    if (disabled) evidence = 'EHR 8.1.2 hides this mode on this map. Choose a different pairing.'
    byId('mode-proof').textContent = evidence
    byId('plan-match').textContent = label + ' • ' + maps[id]
    byId('mode-plan').hidden = disabled
    byId('match-how').textContent = disabled ? evidence :
      (id >= 6 ? 'Install a compatible map first. ' : '') +
      'In Edit, choose ' + (id === 8 ? 'your custom map' : maps[id]) + ' and ' + label + '. ' +
      (rule === 'Standard' ? 'For a first game, enable one Impostor. ' : '') + hint
    // Only fields chosen from this page’s own options go into a shared URL.
    byId('match-pick').dataset.game = id === 0 && rule === 'Standard' ? '' :
      '&map=' + id + '&mode=' + rule
    byId('match-pick').dataset.unavailable = String(disabled)
  }
  ;[map, mode].forEach(select => select.addEventListener('change', update))
  update()
  byId('match-pick').hidden = false
})()
