#!/usr/bin/env bash
# End-to-end check of the API against a running server.
# Usage: scripts/smoke-test.sh [base-url]     (default http://localhost:5116)
# Needs curl and jq. Uses the sample exports in tests/ChatPersona.Tests/Samples.
set -euo pipefail

BASE="${1:-http://localhost:5116}"
SAMPLES="$(cd "$(dirname "$0")/../tests/ChatPersona.Tests/Samples" && pwd)"
EMAIL="smoke-$(date +%s)@example.com"
PASS=0; FAIL=0

check() { # name expected actual
  if [[ "$2" == "$3" ]]; then PASS=$((PASS+1)); echo "  PASS  $1";
  else FAIL=$((FAIL+1)); echo "  FAIL  $1 (expected '$2', got '$3')"; fi
}

# call METHOD PATH [curl args...] -> prints "STATUS BODY"
call() {
  local method=$1 path=$2; shift 2
  curl -s -o /tmp/smoke-body -w '%{http_code}' -X "$method" "$BASE$path" "$@"
}

TERMS_VERSION=$(curl -s "$BASE/terms" | jq -r .version)
check "GET /terms returns a version" "true" "$([[ -n "$TERMS_VERSION" ]] && echo true || echo false)"

status=$(call POST /auth/register -H 'Content-Type: application/json' -d "{\"email\":\"$EMAIL\",\"password\":\"short\"}")
check "register rejects a weak password" "400 weak_password" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST /auth/register -H 'Content-Type: application/json' -d "{\"email\":\"$EMAIL\",\"password\":\"correct-horse-1\"}")
check "register returns tokens" "200" "$status"
REFRESH=$(jq -r .refreshToken /tmp/smoke-body)

status=$(call POST /auth/register -H 'Content-Type: application/json' -d "{\"email\":\"$EMAIL\",\"password\":\"correct-horse-1\"}")
check "register rejects a duplicate email" "409 email_taken" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST /auth/login -H 'Content-Type: application/json' -d "{\"email\":\"$EMAIL\",\"password\":\"wrong-password\"}")
check "login rejects a wrong password" "401 invalid_login" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST /auth/login -H 'Content-Type: application/json' -d "{\"email\":\"${EMAIL^^}\",\"password\":\"correct-horse-1\"}")
check "login works (email is case-insensitive)" "200" "$status"
TOKEN=$(jq -r .accessToken /tmp/smoke-body)
AUTH=(-H "Authorization: Bearer $TOKEN")

status=$(call POST /auth/refresh -H 'Content-Type: application/json' -d "{\"refreshToken\":\"$REFRESH\"}")
check "refresh token gives a new access token" "200" "$status"

status=$(call GET /personas)
check "personas need login" "401" "$status"

status=$(call POST /imports/ "${AUTH[@]}" -F "file=@$SAMPLES/android_12h_dmy.txt" -F consent=false -F "consentVersion=$TERMS_VERSION")
check "upload without consent is refused" "400 consent_required" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST /imports/ "${AUTH[@]}" -F "file=@$SAMPLES/android_12h_dmy.txt" -F consent=true -F consentVersion=old)
check "upload with old terms version is refused" "400 terms_changed" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST /imports/ "${AUTH[@]}" -F "file=@$SAMPLES/not_whatsapp.txt" -F consent=true -F "consentVersion=$TERMS_VERSION")
check "non-WhatsApp file is refused" "400 not_whatsapp" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST /imports/ "${AUTH[@]}" -F "file=@$SAMPLES/android_12h_dmy.txt" -F consent=true -F "consentVersion=$TERMS_VERSION")
check "upload a chat" "201" "$status"
IMPORT_ID=$(jq -r .id /tmp/smoke-body)
check "upload lists both people" "Priya,Rahul" "$(jq -r '[.participants[].name] | sort | join(",")' /tmp/smoke-body)"
check "upload waits for a persona choice" "awaiting_persona" "$(jq -r .status /tmp/smoke-body)"

status=$(call POST "/imports/$IMPORT_ID/persona" "${AUTH[@]}" -H 'Content-Type: application/json' -d '{"name":"Nobody"}')
check "choosing someone not in the chat is refused" "400 unknown_persona" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST "/imports/$IMPORT_ID/persona" "${AUTH[@]}" -H 'Content-Type: application/json' -d '{"name":"Priya"}')
check "choose Priya creates a persona" "201" "$status"
PERSONA_ID=$(jq -r .id /tmp/smoke-body)
check "persona has a style prompt" "true" "$(jq -r '.prompt | contains("You are Priya")' /tmp/smoke-body)"
check "persona has reply examples" "true" "$(jq -r '.exampleCount > 0' /tmp/smoke-body)"

status=$(call POST "/imports/$IMPORT_ID/persona" "${AUTH[@]}" -H 'Content-Type: application/json' -d '{"name":"Priya"}')
check "an import can only be used once" "409 import_used" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call GET "/personas/$PERSONA_ID/examples?take=2" "${AUTH[@]}")
check "examples are paged" "200 2" "$status $(jq -r '.items | length' /tmp/smoke-body)"

status=$(call POST "/personas/$PERSONA_ID/imports" "${AUTH[@]}" -F "file=@$SAMPLES/android_reimport.txt" -F consent=true -F "consentVersion=$TERMS_VERSION")
check "re-import adds only the 3 new messages" "200 3 6" "$status $(jq -r '"\(.newMessages) \(.duplicatesSkipped)"' /tmp/smoke-body)"

status=$(call POST "/personas/$PERSONA_ID/imports" "${AUTH[@]}" -F "file=@$SAMPLES/android_renamed.txt" -F consent=true -F "consentVersion=$TERMS_VERSION")
check "renamed contact needs confirmation" "409 rename_suggested" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST "/personas/$PERSONA_ID/imports" "${AUTH[@]}" -F "file=@$SAMPLES/android_renamed.txt" -F consent=true -F "consentVersion=$TERMS_VERSION" -F confirmRename=true)
check "confirmed rename merges with nothing new" "200 0" "$status $(jq -r .newMessages /tmp/smoke-body)"

status=$(call POST "/personas/$PERSONA_ID/imports" "${AUTH[@]}" -F "file=@$SAMPLES/android_24h_mdy.txt" -F consent=true -F "consentVersion=$TERMS_VERSION")
check "a different chat is refused" "400 persona_not_in_chat" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call GET "/personas/$PERSONA_ID" "${AUTH[@]}")
check "persona now has 3 more messages" "200 37" "$status $(jq -r .messageCount /tmp/smoke-body)"

# ---------- chat ----------
# EXPECT_SOURCE: "retrieval" (no model), "model" (a model server is running) or empty to accept any.
EXPECT_SOURCE="${EXPECT_SOURCE:-}"
JSON=(-H 'Content-Type: application/json')

status=$(call POST "/personas/$PERSONA_ID/chat" "${AUTH[@]}" "${JSON[@]}" -d '{"message":"   "}')
check "empty chat message is refused" "400 empty_message" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST "/personas/$PERSONA_ID/chat" "${AUTH[@]}" "${JSON[@]}" -d '{"message":"kya kar rahi ho"}')
check "chat returns a reply" "200 true" "$status $(jq -r '.reply.lines | length > 0' /tmp/smoke-body)"
REPLY_ID=$(jq -r .reply.id /tmp/smoke-body)
SOURCE=$(jq -r .meta.source /tmp/smoke-body)
check "reply comes from the expected source" "${EXPECT_SOURCE:-$SOURCE}" "$SOURCE"
check "reply used real examples" "true" "$(jq -r '.meta.examplesUsed > 0' /tmp/smoke-body)"
echo "        reply: $(jq -c .reply.lines /tmp/smoke-body)  [source: $SOURCE]"

curl -sN -X POST "$BASE/personas/$PERSONA_ID/chat/stream" "${AUTH[@]}" "${JSON[@]}" -d '{"message":"movie chalein kal?"}' > /tmp/smoke-stream
check "stream sends start, tokens and done" "true" \
  "$(grep -q '^event: start' /tmp/smoke-stream && grep -q '^event: token' /tmp/smoke-stream && grep -q '^event: done' /tmp/smoke-stream && echo true || echo false)"
DONE=$(grep -A1 '^event: done' /tmp/smoke-stream | sed -n 's/^data: //p')
check "stream's final reply has lines" "true" "$(jq -r '.reply.lines | length > 0' <<<"$DONE")"

status=$(call GET "/personas/$PERSONA_ID/chat" "${AUTH[@]}")
check "history has both exchanges (4 messages)" "200 4" "$status $(jq -r .total /tmp/smoke-body)"

status=$(call POST "/personas/$PERSONA_ID/chat/$REPLY_ID/feedback" "${AUTH[@]}" "${JSON[@]}" -d '{"rating":"sideways"}')
check "unknown rating is refused" "400 invalid_rating" "$status $(jq -r .code /tmp/smoke-body)"

status=$(call POST "/personas/$PERSONA_ID/chat/$REPLY_ID/feedback" "${AUTH[@]}" "${JSON[@]}" -d '{"rating":"up","editedText":"padhai kar rahi hu yaar 😭\nbaad me baat karte"}')
check "edited reply is saved" "200 2" "$status $(jq -r '.lines | length' /tmp/smoke-body)"

status=$(call POST "/personas/$PERSONA_ID/chat" "${AUTH[@]}" "${JSON[@]}" -d '{"message":"kya kar rahi ho"}')
if [[ "$SOURCE" == "retrieval" ]]; then
  check "the edited reply is used next time for the same message" "padhai kar rahi hu yaar 😭" "$(jq -r '.reply.lines[0]' /tmp/smoke-body)"
fi

status=$(call DELETE "/personas/$PERSONA_ID/chat" "${AUTH[@]}")
check "clear conversation" "204" "$status"
status=$(call GET "/personas/$PERSONA_ID/chat" "${AUTH[@]}")
check "conversation is empty after clearing" "0" "$(jq -r .total /tmp/smoke-body)"

status=$(call GET "/personas/../etc" "${AUTH[@]}")
check "path tricks in ids are refused" "true" "$([[ "$status" == 404 || "$status" == 400 ]] && echo true || echo false)"

status=$(call DELETE "/personas/$PERSONA_ID" "${AUTH[@]}")
check "delete persona" "204" "$status"
status=$(call GET "/personas/$PERSONA_ID" "${AUTH[@]}")
check "deleted persona is gone" "404" "$status"

status=$(call DELETE /account "${AUTH[@]}")
check "delete account" "204" "$status"
status=$(call POST /auth/login -H 'Content-Type: application/json' -d "{\"email\":\"$EMAIL\",\"password\":\"correct-horse-1\"}")
check "deleted account cannot log in" "401" "$status"

echo
echo "$PASS passed, $FAIL failed"
[[ $FAIL -eq 0 ]]
