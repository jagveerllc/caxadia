#!/usr/bin/env bash
# What Caxadia's chart must do: the checks that every app has (checks.sh), then its own.
# shellcheck source=charts/caxadia/ci/checks.sh
. "$(dirname "${BASH_SOURCE[0]}")/checks.sh"

public=$(deployment backend -f "$ci/public-values.yaml")

echo "# Caxadia's own settings"

expect_has "an instance is private" "$(setting Instance__Visibility)" 'value: "private"'
expect_has "...unless it says so" "$public" 'value: "public"' 'value: "Example Social"'
expect_refused "it can't be anything else" "/config/instance/visibility" --set config.instance.visibility=open
expect_has "push and link cards can be turned on and off" \
  "$(deployment backend --set config.features.push=true,config.features.linkPreviews=false)" "name: Features__Push" "name: Features__LinkPreviews"
expect_has "Chat can be sold on its own" "$(setting Commerce__Resources__Chat --set config.commerce.resources.chat=studio)" 'value: "studio"'
expect_has "Chat has time to settle its usage while a pod stops" "$api" "terminationGracePeriodSeconds: 200"
expect_has "limits and retention reach the API, 0 included" "$public" \
  "name: RateLimits__Actor__WritesPerMinute" "name: RateLimits__Team__PostsPerHour" 'value: "600"' \
  "name: RateLimits__VisitorDownloadsMb" 'value: "1024"' \
  "name: Retention__DeletedContentDays" 'value: "0"' "name: Retention__ExportDays" 'value: "3"' "name: Jobs__Enabled"
expect_lacks "what isn't set is left to the app" "$api" Retention__ Media__MaxImageBytes Storage__MaxFileBytes
for key in retention.notificationDays rateLimits.actor.writesPerMinute; do
  expect_refused "$key isn't below 0" "/config/${key//.//}" --set "config.$key=-1"
done
for section in retention rateLimits media; do
  expect_refused "config.$section has no other settings" "additional properties 'unknown'" --set "config.$section.unknown=1"
done

echo "# Media"

expect_has "images are in the database" "$(setting Storage__Provider)" 'value: "database"'
expect_has "...or in S3, with a key" "$public" "name: Storage__S3__Bucket" 'value: "http://minio.storage.svc:9000"' \
  "name: Storage__S3__ForcePathStyle" "name: Storage__MaxFileBytes" 'value: "20971520"'
s3=(--set "config.storage.provider=s3,config.storage.s3.bucket=media")
expect_secret storage-s3-secret-access-key Storage__S3__SecretAccessKey "${s3[@]}" --set config.storage.s3.accessKeyId=AKID
expect_lacks "...or as the pods' own identity" "$(deployment backend "${s3[@]}")" Storage__S3__AccessKeyId
expect_has "...or in Google Cloud Storage" "$(setting Storage__Gcs__Bucket --set config.storage.provider=gcs,config.storage.gcs.bucket=media)" 'value: "media"'
for provider in s3 gcs filesystem; do
  expect_refused "$provider alone is refused" "/config/storage" --set "config.storage.provider=$provider"
done
expect_refused "a file has at most 100 MiB" "/config/storage/maxFileBytes" --set config.storage.maxFileBytes=209715200
expect_refused "a signed address lasts at most a day" "/config/media/signedUrlMinutes" --set config.media.signedUrlMinutes=1441

echo "# The web app"

expect_has "reader pages and what search engines read come from the backend" "$via_ingress" \
  "/read prefix backend" "/sitemap.xml exact backend" "/robots.txt exact backend"
expect_has "requests have a largest size" "$(variable frontend NGINX_API_MAX_BODY_SIZE --set frontend.apiMaxBodySize=4m)" 'value: "4m"'
expect_refused "...in nginx's words" "/frontend/apiMaxBodySize" --set frontend.apiMaxBodySize=lots

finish
