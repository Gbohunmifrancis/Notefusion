"""The publishing studio: arrangements of a song for sale on ArrangeMe (docs/ARRANGEME.md).

Admin only, and apart from every user's transcription by construction. A song is read once by the
engine exactly as a user's upload or link is (the queue's lowest lane, ``PRIORITY_STUDIO``, which waits
until no one else's job is waiting or running), and everything the studio is tuned for happens after
that, in this package, on the reading it keeps: rhythms written for the format's readers
(``rhythm.for_print``), a key and register for the format (``keys``), the arrangement itself
(``arrange``: SATB choir, easy piano), the engraved US Letter PDF with ArrangeMe's credits and
copyright footer (``engrave``), and its checks (``checks``). Nothing here is imported by the
transcription path, and nothing here changes a setting that path reads.
"""
