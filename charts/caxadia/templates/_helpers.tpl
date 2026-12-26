{{/* What is Caxadia's own in the shared templates (_common.tpl). */}}

{{- define "caxadia.own.secretKeys" -}}
{{- if eq .Values.config.storage.provider "s3" }}
- { key: storage-s3-secret-access-key, setting: Storage__S3__SecretAccessKey, needed: {{ not (empty .Values.config.storage.s3.accessKeyId) }}, by: config.storage.s3.accessKeyId }
{{- end }}
{{- end }}

{{- define "caxadia.own.env" -}}
{{- range $section := list "storage" "media" "jobs" "retention" }}
{{- include "caxadia.setting" (dict "name" (title $section) "value" (get $.root.Values.config $section)) }}
{{- end }}
{{- end }}

{{- define "caxadia.own.settings" -}}
{{- end }}

{{- define "caxadia.own.frontendEnv" -}}
- name: NGINX_API_MAX_BODY_SIZE
  value: {{ .Values.frontend.apiMaxBodySize | quote }}
{{- end }}

{{/* Articles as pages of their own, and what search engines read. */}}
{{- define "caxadia.own.routes" -}}
- { path: /read }
- { path: /sitemap.xml, exact: true }
- { path: /robots.txt, exact: true }
{{- end }}

{{- define "caxadia.own.hosts" -}}
{{- end }}
