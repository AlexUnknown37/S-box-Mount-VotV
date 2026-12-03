#!/bin/bash
# votv-nav.sh <shot-name> <drive cmd>...   Drives the real VotV window, then saves a screenshot (+ half-size copy).
cd /c/Users/alexi/.t3/projects/sbox-mounting; D=build/verification/coord-real
name=$1; shift
[ $# -gt 0 ] && um win drive --proc VotV-Win64-Shipping focus "$@" 2>&1 | grep -v -E "^ready|-> ok" 
sleep ${WAIT:-0.6}
um win shot --exe VotV-Win64-Shipping.exe $D/$name.png --scale ${SCALE:-0.5} >/dev/null 2>&1
echo $D/${name}_small.png
