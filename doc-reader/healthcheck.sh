#!/bin/sh
set -eu

# Check HTTP readiness without running inference or changing the document index.
curl --fail --silent --show-error --max-time 7 http://127.0.0.1:8080/health/ready > /dev/null
