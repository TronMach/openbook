#!/bin/sh
# Checks that every script the sign-in page loads answers as JavaScript, Blazor's own (_framework/blazor.web.js)
# included (CI, Linux). A page without it still shows, and its forms still post, but nothing on it responds to clicks
# or typing: the 0.23.0 image shipped that way, and health checks and form posts alone didn't notice.
#   tools/check-page-scripts.sh <address>
address="${1%/}"
page=$(curl -fsSL "$address/login") || { echo "The sign-in page didn't answer."; exit 1; }
scripts=$(printf '%s' "$page" | grep -o '<script[^>]* src="[^"]*"' | sed 's/.* src="\([^"]*\)"/\1/' | grep -v '^https\?://')
case "$scripts" in
    *_framework/blazor.web*) ;;
    *) echo "The sign-in page doesn't load Blazor's script."; exit 1 ;;
esac
failed=0
for script in $scripts; do
    path="/${script#/}"
    answer=$(curl -sS -o /dev/null -w '%{http_code} %{content_type}' "$address$path")
    case "$answer" in
        "200 text/javascript"*|"200 application/javascript"*) ;;
        *) echo "$path answered $answer, not a script."; failed=1 ;;
    esac
done
[ "$failed" = 0 ] && echo "All $(printf '%s\n' "$scripts" | wc -l | tr -d ' ') scripts on the sign-in page load."
exit "$failed"
