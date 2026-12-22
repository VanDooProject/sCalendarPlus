/*
 * Embeds sCalendarPlus booking pages and calendars in any website (docs/architecture/booking.md, embed.md):
 *
 *   <scal-booking page="my-page" theme="light" lang="de"></scal-booking>
 *   <scal-calendar calendar="secret of a share link" view="agenda"></scal-calendar>
 *   <script async src="https://calendar.example.com/embed.js"></script>
 *
 * The elements start whenever they are added to a page. <div data-scal-booking="my-page"> and
 * <div data-scal-calendar="secret"> work as well, but only on the page before the script.
 *
 * For website builders that only ask for a script address and a tag name (Wix), the address can name
 * what to show, and then defines a tag of its own for it:
 *
 *   embed.js?page=my-page       <scal-booking-my-page>
 *   embed.js#calendar=SECRET    <scal-calendar-…> with the first 8 characters of the secret, in lower
 *                               case. In the fragment, because browsers never send that to a server.
 *
 * The other options (`theme`, `lang`, `title`, `view`) can be added in the same place.
 *
 * Each element gets an iframe that follows the height of its content. After a booking the element
 * fires `scal:booked` (bubbles, no personal data), e.g. for a thank-you page.
 */
;(function () {
  var address = ownAddress()
  if (!address) return
  var origin = address.origin

  /** Null in `currentScript` means loaded as a module: then the stack trace names this file. */
  function ownAddress() {
    var script = document.currentScript
    if (script && script.src) return new URL(script.src)
    var match = /https?:\/\/[^\s/()@]+\/embed\.js(\?[^\s:()#]*)?(#[^\s:()]*)?/.exec(
      new Error().stack || '',
    )
    return match && new URL(match[0])
  }

  function addressOf(path, options, option) {
    var url = new URL(path, origin)
    options.forEach(function (name) {
      var value = option(name)
      if (value) url.searchParams.set(name, value)
    })
    return url
  }

  function bookingAddress(page, option) {
    return addressOf('/embed/book/' + encodeURIComponent(page), booking.options, option)
  }

  function calendarAddress(secret, option) {
    var url = addressOf('/embed/calendar', calendar.options, option)
    // In the fragment: browsers never send it, so the secret stays out of server logs.
    url.hash = secret
    return url
  }

  var booking = {
    attribute: 'page',
    options: ['theme', 'lang'],
    address: bookingAddress,
    title: 'Booking',
  }
  var calendar = {
    attribute: 'calendar',
    options: ['theme', 'lang', 'view'],
    address: calendarAddress,
    title: 'Calendar',
  }

  /** Puts the iframe into `parent`; events fire on `element`. */
  function addFrame(parent, element, url, title) {
    var frame = document.createElement('iframe')
    frame.src = url.href
    frame.title = title
    frame.style.display = 'block'
    frame.style.width = '100%'
    frame.style.height = '700px'
    frame.style.border = '0'
    // On a dark website the iframe would inherit `dark` and paint a box behind a transparent page.
    frame.style.colorScheme = 'normal'
    function onMessage(event) {
      if (event.source !== frame.contentWindow || event.origin !== origin || !event.data) return
      if (event.data.type === 'scal:height' && event.data.height > 0) {
        frame.style.height = Math.ceil(event.data.height) + 'px'
      } else if (event.data.type === 'scal:booked') {
        element.dispatchEvent(new CustomEvent('scal:booked', { bubbles: true }))
      }
    }
    window.addEventListener('message', onMessage)
    parent.appendChild(frame)
    return {
      frame: frame,
      remove: function () {
        window.removeEventListener('message', onMessage)
        frame.remove()
      },
    }
  }

  function embed(element) {
    if (element.hasAttribute('data-scal-ready')) return
    element.setAttribute('data-scal-ready', '')
    function option(name) {
      return element.getAttribute('data-' + name)
    }
    var secret = option('scal-calendar')
    var kind = secret ? calendar : booking
    var url = kind.address(secret || option('scal-booking'), option)
    addFrame(element, element, url, option('title') || kind.title)
  }

  /** `defaults` (URLSearchParams) apply where the element has no attribute of that name. */
  function define(tag, kind, defaults) {
    if (customElements.get(tag)) return
    customElements.define(
      tag,
      class extends HTMLElement {
        static get observedAttributes() {
          return [kind.attribute, 'title'].concat(kind.options)
        }

        constructor() {
          super()
          // Keeps the website's styles, and frameworks that own its elements, away from the iframe.
          this.attachShadow({ mode: 'open' })
          this.current = null
        }

        connectedCallback() {
          // An unknown element is inline, and in a flex container only as wide as its content.
          if (getComputedStyle(this).display === 'inline') this.style.display = 'block'
          if (!this.style.width) this.style.width = '100%'
          this.update()
        }

        disconnectedCallback() {
          this.clear()
        }

        attributeChangedCallback() {
          if (this.isConnected) this.update()
        }

        clear() {
          if (this.current) this.current.remove()
          this.current = null
        }

        update() {
          var option = (name) => this.getAttribute(name) || defaults.get(name)
          var target = option(kind.attribute)
          if (!target) return this.clear()
          var url = kind.address(target, option)
          var title = option('title') || kind.title
          if (this.current && this.current.frame.src === url.href) {
            this.current.frame.title = title
            return
          }
          this.clear()
          this.current = addFrame(this.shadowRoot, this, url, title)
        }
      },
    )
  }

  define('scal-booking', booking, new URLSearchParams())
  define('scal-calendar', calendar, new URLSearchParams())
  // One tag per page or calendar: a tag can be defined only once per document, so with a shared one
  // the second booking page of a website would show the first.
  var page = address.searchParams.get('page')
  if (page && /^[a-z0-9]+(-[a-z0-9]+)*$/.test(page)) {
    define('scal-booking-' + page, booking, address.searchParams)
  }
  var fragment = new URLSearchParams(address.hash.slice(1))
  var secret = fragment.get('calendar')
  if (secret && /^[\w-]+$/.test(secret)) {
    define('scal-calendar-' + secret.slice(0, 8).toLowerCase(), calendar, fragment)
  }

  function start() {
    document.querySelectorAll('[data-scal-booking], [data-scal-calendar]').forEach(embed)
  }
  if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', start)
  else start()
})()
