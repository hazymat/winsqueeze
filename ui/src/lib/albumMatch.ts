// Is an album in the timeline (MusicBrainz's title) one you have? Your titles come from tags and folder names, so accents, punctuation, "The", edition notes, disc numbers and an "Artist - " in front don't count
const plainTitle = (title: string) => String(title ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase().replace(/&/g, 'and').replace(/\bvolume\b/g, 'vol').replace(/[^\p{L}\p{N}]+/gu, '')
const edition_note = /\s*[([][^)\]]*(remaster|edition|deluxe|expanded|anniversary|bonus|\b(cd|disc|disk)\s*\d|\d\s+of\s+\d)[^)\]]*[)\]]/gi
const disc_onwards = /[\s,:;([–-]+(cd|disc|disk)\s*[-_]?\s*(\d+|[ivx]+|one|two|three|four)\b.*$/i
const complete_recordings = /\s*[:–-]\s*the complete [^:]*$/i
// "Keith Jarrett Discography - My Song" is "My Song"
const withoutArtist = (title: string, artist: string) => { const dash = title.indexOf(' - '), wanted = plainTitle(artist); return dash > 0 && wanted && plainTitle(title.slice(0, dash)).includes(wanted) ? title.slice(dash + 3) : title }
const looseTitle = (title: string) => { const album = title.replace(edition_note, '').replace(disc_onwards, '').replace(complete_recordings, '').replace(/\s0\d$/, '').replace(/^(the|an?)\s+/i, ''); return plainTitle(album) || plainTitle(title) }
// The same album or song, but for all that
export const sameTitle = (title: string, other_title: string, artist = '') => !!plainTitle(title) && !!other_title && looseTitle(withoutArtist(title, artist)) === looseTitle(withoutArtist(other_title, artist))

// Finds one of your albums by a timeline title: the same title first, then the same but for edition, disc and "The". Earlier albums in the list win
export function albumFinder<OwnedAlbum>(albums: OwnedAlbum[], titleOf: (album: OwnedAlbum) => string, artist: string) {
  const by_title = new Map<string, OwnedAlbum>(), by_loose_title = new Map<string, OwnedAlbum>()
  for (const album of albums) {
    const title = withoutArtist(titleOf(album) || '', artist), exact = plainTitle(title), loose = looseTitle(title)
    if (exact && !by_title.has(exact)) by_title.set(exact, album)
    if (loose && !by_loose_title.has(loose)) by_loose_title.set(loose, album)
  }
  return (title: string) => by_title.get(plainTitle(title)) ?? by_loose_title.get(looseTitle(title))
}
