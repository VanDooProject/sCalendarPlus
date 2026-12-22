/** Leaves the app for a page of another site (the payment provider's checkout or portal). */
export function leaveTo(url: string): void {
  window.location.assign(url)
}
