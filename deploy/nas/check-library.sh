#!/bin/sh
set -eu

# This tiny marker is provisioned by the NAS administrator inside the source library.
if IFS= read -r marker 2>/dev/null < "$1/.doc-reader-nas" &&
   [ "$marker" = "doc-reader-library-v1" ]; then
    exit 0
fi

echo 'NAS library probe failed: the share marker is unavailable or invalid.' >&2
exit 1
