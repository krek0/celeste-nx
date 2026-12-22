#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>
#define SHADER_KEY 20
bool CelesteShadersOpen(void);
bool CelesteShaderKnown(const uint8_t *key);
void *CelesteShaderGet(const uint8_t *key, size_t *size); // To free, or NULL
void CelesteShaderPut(const uint8_t *key, const void *data, size_t size); // Without data: only that the key was seen
void CelesteShaderForget(const uint8_t *key);
