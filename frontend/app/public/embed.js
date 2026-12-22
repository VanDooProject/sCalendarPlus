/*
 * Embeds sCalenderPlus booking pages and calendars in any website (docs/architecture/booking.md, embed.md):
 *
 *   <div data-scal-booking="my-page" data-theme="light" data-lang="de"></div>
 *   <div data-scal-calendar="secret of a share link" data-view="agenda"></div>
 *   <script async src="https://calendar.example.com/embed.js"></script>
 *
 * Each element gets an iframe that follows the height of its content. After a booking the element
 * fires `scal:booked` (bubbles, no personal data), e.g. for a thank-you page.
 */
;(function () {
  var script = document.currentScript
  if (!script) return
  var origin = new URL(script.src).origin

  function embed(element) {
    if (element.hasAttribute('data-scal-ready')) return
    element.setAttribute('data-scal-ready', '')
    var calendar = element.getAttribute('data-scal-calendar')
    var url = new URL(
      calendar
        ? '/embed/calendar'
        : '/embed/book/' + encodeURIComponent(element.getAttribute('data-scal-booking')),
      origin,
    )
    // In the fragment: browsers never send it, so the secret stays out of server logs.
    if (calendar) url.hash = calendar
    ;['theme', 'lang', 'view'].forEach(function (name) {
      var value = element.getAttribute('data-' + name)
      if (value) url.searchParams.set(name, value)
    })
    var frame = document.createElement('iframe')
    frame.src = url.href
    frame.title = element.getAttribute('data-title') || (calendar ? 'Calendar' : 'Booking')
    frame.style.width = '100%'
    frame.style.height = '700px'
    frame.style.border = '0'
    window.addEventListener('message', function (event) {
      if (event.source !== frame.contentWindow || event.origin !== origin || !event.data) return
      if (event.data.type === 'scal:height' && event.data.height > 0) {
        frame.style.height = Math.ceil(event.data.height) + 'px'
      } else if (event.data.type === 'scal:booked') {
        element.dispatchEvent(new CustomEvent('scal:booked', { bubbles: true }))
      }
    })
    element.appendChild(frame)
  }

  function start() {
    document.querySelectorAll('[data-scal-booking], [data-scal-calendar]').forEach(embed)
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start)
  else start()
})()
