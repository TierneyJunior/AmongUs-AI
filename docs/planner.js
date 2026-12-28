const byId = id => document.getElementById(id)
const seats = Array.from({length:15}, () => byId('seats').appendChild(document.createElement('i')))
const lineups = [['lineup-small', 1, 3], ['lineup-party', 3, 7], ['lineup-max', 1, 14]]

function render() {
  const humans = byId('people').valueAsNumber
  const slider = byId('bots')
  slider.max = 15 - humans
  slider.disabled = humans === 15
  const guests = Math.min(15-humans, slider.valueAsNumber)
  slider.value = guests
  const pick = byId('match-pick').dataset
  const unavailable = pick.unavailable === 'true'
  byId('share-lineup').hidden = unavailable
  byId('lineup-url').value = unavailable ? '' :
    'https://tierneyjunior.github.io/AmongUs-AI/?crew=' + humans + '-' + guests + (pick.game || '') + '#preview'
  byId('copy-status').textContent = ''
  const free = 15 - humans - guests
  for (const [id, people, bots] of lineups) {
    byId(id).setAttribute('aria-pressed', String(people === humans && bots === guests))
  }
  seats.forEach((cell, n) => cell.className = n < humans ? 'friend' : n < humans+guests ? 'guest' : '')
  const qty = (n, word) => n+' '+word+(n===1 ? '' : 's')
  byId('people-total').textContent = qty(humans,'human')
  byId('bot-total').textContent = qty(guests,'AI guest')
  byId('free-total').textContent = qty(free,'seat')+' free'
  const total = humans + guests
  const crew = humans === 1 ? 'You' : 'You + ' + qty(humans - 1, 'friend')
  byId('plan-total').textContent = crew + (guests ? ' + ' + qty(guests, 'AI guest') : ' · No AI guests')
  byId('plan-game').href = unavailable ? '#maps' : '#play'
  byId('plan-game').textContent = unavailable ? 'Choose an available map and mode →' : !guests ? 'Playing without bots? →' : total < 4 ?
    'See how to get started →' : 'Set up this ' + total + '-player game →'
  byId('add-step').hidden = !guests || unavailable
  byId('no-ai').hidden = !!guests
  byId('capacity-tip').textContent = total > 10 ? 'Use a 15-seat lobby. ' : ''
  byId('add-how').textContent = guests ? guests + ' → Add & run' : ''
  byId('start-how').textContent = total < 4 ?
    'For a first game, bring the total up to 4 before you start.' :
    'When all ' + total + ' players are in, close Edit and press Start.'
  byId('suggest').textContent = humans+guests < 4 ? 'For a first game, try four players in total with one Impostor.' :
    humans === 15 ? 'All seats are taken by people. Leave a space if you want a bot to join.' :
    free === 0 ? 'Your lobby is full. Reduce the guest count to save a seat for a friend.' :
    'Leave space for friends or use Max in the lobby to fill every free seat.'
}

for (const id of ['people','bots']) byId(id).addEventListener('input', render)

function setLineup(people, bots) {
  byId('people').value = people
  // Range inputs clamp immediately, even when they are disabled.
  byId('bots').max = 15 - people
  byId('bots').value = bots
  render()
}

for (const [id, people, bots] of lineups) {
  byId(id).addEventListener('click', () => setLineup(people, bots))
}

// Never forward the current URL, other parameters or a room code.
for (const id of ['ship-select', 'mode-select']) byId(id).addEventListener('change', render)
const counts = new URLSearchParams(location.search).getAll('crew')
const valid = counts.length === 1 && /^([1-9]|1[0-5])-(0|[1-9]|1[0-4])$/.exec(counts[0])
if (valid && Number(valid[1]) + Number(valid[2]) <= 15) {
  setLineup(Number(valid[1]), Number(valid[2]))
} else {
  render()
}

const link = byId('lineup-url')
link.addEventListener('click', () => link.select())
byId('copy-lineup').addEventListener('click', async () => {
  const url = link.value
  const status = byId('copy-status')
  try {
    await navigator.clipboard.writeText(url)
    if (url === link.value) status.textContent = 'Lineup link copied.'
  } catch {
    if (url !== link.value) return
    link.focus()
    link.select()
    status.textContent = 'Use Copy on the selected link.'
  }
})
